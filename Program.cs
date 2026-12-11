using System.Text.Json;
using System.Threading.RateLimiting;
using LogPrint.Fretes.Models;
using LogPrint.Fretes.Services;
using Microsoft.AspNetCore.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// Railway (e outros) informam a porta em PORT.
var port = Environment.GetEnvironmentVariable("PORT") ?? "8080";
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

builder.Services.AddMemoryCache();
builder.Services.AddSingleton<ConfiguracaoService>();
builder.Services.AddSingleton(sp => sp.GetRequiredService<ConfiguracaoService>().MelhorEnvio);
builder.Services.AddSingleton<TabelaFretesService>();
builder.Services.AddSingleton<CorreiosImpressoService>();
builder.Services.AddHttpClient<ViaCepClient>(c => c.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHttpClient<MelhorEnvioClient>(c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddScoped<ConsultaService>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);

// Limite de tentativas de senha: 10 por minuto por IP.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Request.Headers["X-Forwarded-For"].ToString() is { Length: > 0 } f ? f.Split(',')[0].Trim()
            : ctx.Connection.RemoteIpAddress?.ToString() ?? "?",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();
var cfg = app.Services.GetRequiredService<ConfiguracaoService>();
app.UseRateLimiter();

const string Consulta = "consulta", Admin = "admin";
static string? Sessao(HttpContext c) => c.Request.Headers["X-Sessao"].ToString() is { Length: > 0 } s ? s : null;

// Rotas de consulta exigem sessão quando existe senha de consulta. Rotas /api/admin cuidam de si mesmas.
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path;
    var livre = p.StartsWithSegments("/api/health") || p.StartsWithSegments("/api/login") || p.StartsWithSegments("/api/admin");
    if (p.StartsWithSegments("/api") && !livre && cfg.SenhaConsultaDefinida && !cfg.SessaoValida(Sessao(ctx), Consulta))
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await ctx.Response.WriteAsJsonAsync(new { erro = "Faça login para consultar." });
        return;
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

// ---------------- Consulta ----------------

app.MapGet("/api/health", (TabelaFretesService t, CorreiosImpressoService cor) => Results.Ok(new
{
    correios = new { nome = cor.Tabela.Nome, vigencia = cor.Tabela.Vigencia, produtos = cor.Tabela.Produtos },
    ok = true,
    senhaObrigatoria = cfg.SenhaConsultaDefinida,
    melhorEnvio = new { ambiente = cfg.MelhorEnvio.Ambiente, tokenConfigurado = cfg.MelhorEnvio.Configurado, cepOrigem = cfg.MelhorEnvio.CepOrigem },
    baseFretes = new { cotacoes = t.Base.Cotacoes.Length, cidades = t.CidadesComCotacao, atualizadoEm = t.Base.AtualizadoEm, transportadoras = t.Base.Transportadoras },
}));

app.MapPost("/api/login", (SenhaRequest r) =>
{
    if (!cfg.SenhaConsultaDefinida) return Results.Ok(new { sessao = cfg.NovaSessao(Consulta, TimeSpan.FromHours(12)) });
    return cfg.VerificarSenhaConsulta(r.Senha ?? "")
        ? Results.Ok(new { sessao = cfg.NovaSessao(Consulta, TimeSpan.FromHours(12)) })
        : Results.Json(new { erro = "Senha inválida." }, statusCode: 401);
}).RequireRateLimiting("login");

// Lista compacta para o autocompletar: [ibge, nome, uf, temCotacao]
app.MapGet("/api/municipios", (TabelaFretesService t) =>
{
    var com = t.IbgesComCotacao.ToHashSet();
    return Results.Ok(t.Municipios.Values.Select(m => new object[] { m.Ibge, m.Nome, m.Uf, com.Contains(m.Ibge) ? 1 : 0 }));
});

app.MapGet("/api/cep/{cep}", async (string cep, ViaCepClient v, CancellationToken ct) =>
    await v.BuscarAsync(cep, ct) is { } e ? Results.Ok(e) : Results.NotFound(new { erro = "CEP não encontrado." }));

app.MapPost("/api/frete/consultar", async (ConsultaRequest req, ConsultaService s, CancellationToken ct) =>
{
    try { return Results.Ok(await s.ConsultarAsync(req, ct)); }
    catch (ConsultaInvalidaException e) { return Results.BadRequest(new { erro = e.Message }); }
    catch (HttpRequestException e) { return Results.Problem($"Falha ao consultar serviço externo: {e.Message}", statusCode: 502); }
    catch (TaskCanceledException) { return Results.Problem("Serviço externo demorou demais para responder.", statusCode: 504); }
});

// ---------------- Administração ----------------

object EstadoAdmin() => new
{
    melhorEnvio = new
    {
        ambiente = cfg.MelhorEnvio.Ambiente,
        tokenConfigurado = cfg.MelhorEnvio.Configurado,
        finalToken = cfg.FinalToken,
        fonteToken = cfg.FonteToken,
        emailContato = cfg.EmailContato,
        userAgent = cfg.MelhorEnvio.UserAgent,
        cepOrigem = cfg.MelhorEnvio.CepOrigem,
    },
    senhaConsultaDefinida = cfg.SenhaConsultaDefinida,
    persistenciaOk = cfg.PersistenciaOk,
    atualizadoEm = cfg.AtualizadoEm,
};

app.MapGet("/api/admin/status", () => Results.Ok(new { adminConfigurado = cfg.AdminConfigurado, persistenciaOk = cfg.PersistenciaOk }));

app.MapPost("/api/admin/primeiro-acesso", (PrimeiroAcessoRequest r) =>
{
    if (cfg.AdminConfigurado) return Results.Json(new { erro = "A senha de administrador já foi criada. Use o login." }, statusCode: 409);
    if (!cfg.VerificarCodigo(r.Codigo ?? "")) return Results.Json(new { erro = "Código de primeiro acesso inválido." }, statusCode: 401);
    if (string.IsNullOrEmpty(r.NovaSenha)) return Results.BadRequest(new { erro = "Informe a nova senha de administrador." });
    var erros = cfg.Alterar(new(null, false, null, null, null, null, false, r.NovaSenha));
    return erros.Count > 0 ? Results.BadRequest(new { erro = string.Join(" ", erros) })
        : Results.Ok(new { sessao = cfg.NovaSessao(Admin, TimeSpan.FromHours(4)) });
}).RequireRateLimiting("login");

app.MapPost("/api/admin/login", (SenhaRequest r) =>
    cfg.VerificarSenhaAdmin(r.Senha ?? "")
        ? Results.Ok(new { sessao = cfg.NovaSessao(Admin, TimeSpan.FromHours(4)) })
        : Results.Json(new { erro = "Senha inválida." }, statusCode: 401))
    .RequireRateLimiting("login");

app.MapPost("/api/admin/logout", (HttpContext c) => { cfg.EncerrarSessao(Sessao(c)); return Results.Ok(); });

app.MapGet("/api/admin/config", (HttpContext c) =>
    cfg.SessaoValida(Sessao(c), Admin) ? Results.Ok(EstadoAdmin()) : Results.Json(new { erro = "Sessão expirada." }, statusCode: 401));

app.MapPut("/api/admin/config", (HttpContext c, AdminConfigRequest r) =>
{
    if (!cfg.SessaoValida(Sessao(c), Admin)) return Results.Json(new { erro = "Sessão expirada." }, statusCode: 401);
    var erros = cfg.Alterar(new(r.Token, r.RemoverToken, r.Ambiente, r.Email, r.CepOrigem,
        r.SenhaConsulta, r.RemoverSenhaConsulta, r.NovaSenhaAdmin));
    return erros.Count > 0 ? Results.BadRequest(new { erro = string.Join(" ", erros) }) : Results.Ok(EstadoAdmin());
});

app.MapPost("/api/admin/testar", async (HttpContext c, MelhorEnvioClient me, CancellationToken ct) =>
{
    if (!cfg.SessaoValida(Sessao(c), Admin)) return Results.Json(new { erro = "Sessão expirada." }, statusCode: 401);
    try
    {
        // Cotação de teste: 1 caixa de 5 kg, origem → Av. Paulista (São Paulo).
        var vol = MelhorEnvioClient.Volumes(5, new Caixa(30, 20, 20, 5));
        var (servicos, erro) = await me.CotarAsync("01310100", vol, 0, ct, usarCache: false);
        return Results.Ok(new { ok = erro is null && servicos.Any(s => s.Erro is null), erro, servicos });
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
    {
        return Results.Ok(new { ok = false, erro = $"Sem resposta do Melhor Envio: {e.Message}", servicos = Array.Empty<object>() });
    }
});

app.MapGet("/api/admin/correios", (HttpContext c, CorreiosImpressoService cor) =>
    cfg.SessaoValida(Sessao(c), Admin) ? Results.Ok(new { tabela = cor.Tabela, editada = cor.Editada })
        : Results.Json(new { erro = "Sessão expirada." }, statusCode: 401));

app.MapPut("/api/admin/correios", (HttpContext c, TabelaCorreios t, CorreiosImpressoService cor) =>
{
    if (!cfg.SessaoValida(Sessao(c), Admin)) return Results.Json(new { erro = "Sessão expirada." }, statusCode: 401);
    var erros = cor.Salvar(t);
    return erros.Count > 0 ? Results.BadRequest(new { erro = string.Join(" ", erros) }) : Results.Ok(new { tabela = cor.Tabela, editada = cor.Editada });
});

app.Run();

record SenhaRequest(string? Senha);
record PrimeiroAcessoRequest(string? Codigo, string? NovaSenha);
record AdminConfigRequest(
    string? Token, bool RemoverToken, string? Ambiente, string? Email, string? CepOrigem,
    string? SenhaConsulta, bool RemoverSenhaConsulta, string? NovaSenhaAdmin);
