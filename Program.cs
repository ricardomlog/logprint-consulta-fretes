using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LogPrint.Fretes.Models;
using LogPrint.Fretes.Services;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

// Railway (e outros) informam a porta em PORT.
var port = Environment.GetEnvironmentVariable("PORT") ?? "8080";
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

var meOpt = new MelhorEnvioOptions
{
    Token = cfg["MELHOR_ENVIO_TOKEN"] ?? "",
    Ambiente = cfg["MELHOR_ENVIO_ENV"] ?? "sandbox",
    UserAgent = cfg["MELHOR_ENVIO_USER_AGENT"] ?? "LogPrint Consulta de Fretes (contato@logprint.com.br)",
    CepOrigem = ViaCepClient.Normalizar(cfg["CEP_ORIGEM"]) ?? "13288169",
    BaseUrlOverride = cfg["MELHOR_ENVIO_BASE_URL"],
};
var senha = cfg["APP_SENHA"] ?? "";

builder.Services.AddSingleton(meOpt);
builder.Services.AddSingleton<TabelaFretesService>();
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient<ViaCepClient>(c => c.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHttpClient<MelhorEnvioClient>(c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddScoped<ConsultaService>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);

var app = builder.Build();

if (string.IsNullOrEmpty(senha))
    app.Logger.LogWarning("APP_SENHA não definida: a API está aberta. Defina APP_SENHA para proteger os preços dos parceiros.");

// Senha simples para a API (os preços dos parceiros são sensíveis). /api/health fica aberta.
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path;
    if (senha.Length > 0 && p.StartsWithSegments("/api") && !p.StartsWithSegments("/api/health"))
    {
        var enviada = ctx.Request.Headers["X-Senha"].ToString();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(enviada), Encoding.UTF8.GetBytes(senha)))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await ctx.Response.WriteAsJsonAsync(new { erro = "Senha inválida." });
            return;
        }
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/health", (TabelaFretesService t) => Results.Ok(new
{
    ok = true,
    senhaObrigatoria = senha.Length > 0,
    melhorEnvio = new { ambiente = meOpt.Ambiente, tokenConfigurado = meOpt.Configurado, cepOrigem = meOpt.CepOrigem },
    baseFretes = new { cotacoes = t.Base.Cotacoes.Length, cidades = t.CidadesComCotacao, atualizadoEm = t.Base.AtualizadoEm, transportadoras = t.Base.Transportadoras },
}));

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

app.Run();
