using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;

namespace LogPrint.Fretes.Services;

/// <summary>Configurações editáveis pela área administrativa, gravadas em DATA_DIR/config.json.</summary>
public sealed class ConfigSalva
{
    public string? MelhorEnvioToken { get; set; }
    public string? MelhorEnvioAmbiente { get; set; }
    public string? EmailContato { get; set; }
    public string? CepOrigem { get; set; }
    public string? SenhaConsultaHash { get; set; }
    public string? SenhaAdminHash { get; set; }
    public DateTimeOffset? AtualizadoEm { get; set; }
}

/// <summary>
/// Fonte única das configurações. Ordem de prioridade: painel administrativo (config.json no volume)
/// → variáveis de ambiente → padrão. Também guarda as senhas (hash PBKDF2) e as sessões em memória.
/// </summary>
public sealed partial class ConfiguracaoService
{
    public const string NomeAplicacao = "LogPrint Consulta de Fretes";

    private readonly IConfiguration _env;
    private readonly IMemoryCache _cache;
    private readonly ILogger<ConfiguracaoService> _log;
    private readonly string _arquivo;
    private readonly object _trava = new();
    private ConfigSalva _salva;

    public MelhorEnvioOptions MelhorEnvio { get; } = new();
    public string DiretorioDados { get; }
    public bool PersistenciaOk { get; private set; }

    /// <summary>Código de primeiro acesso, gerado a cada início enquanto não houver senha de administrador.</summary>
    public string? CodigoConfiguracao { get; private set; }

    public ConfiguracaoService(IConfiguration env, IMemoryCache cache, ILogger<ConfiguracaoService> log)
    {
        _env = env; _cache = cache; _log = log;
        DiretorioDados = env["DATA_DIR"] ?? (Directory.Exists("/data") ? "/data" : Path.Combine(AppContext.BaseDirectory, "appdata"));
        _arquivo = Path.Combine(DiretorioDados, "config.json");
        _salva = Carregar();
        TestarPersistencia();
        Aplicar();

        if (!AdminConfigurado)
        {
            CodigoConfiguracao = GerarCodigo();
            _log.LogWarning("Área administrativa sem senha. Código de primeiro acesso: {Codigo}  (acesse /admin.html)", CodigoConfiguracao);
        }
        if (!PersistenciaOk)
            _log.LogWarning("Não foi possível gravar em {Dir}. As configurações do painel serão perdidas no próximo deploy (falta volume?).", DiretorioDados);
    }

    // ---------------- Estado público ----------------

    public bool AdminConfigurado => !string.IsNullOrEmpty(_salva.SenhaAdminHash);
    public bool SenhaConsultaDefinida => !string.IsNullOrEmpty(_salva.SenhaConsultaHash) || !string.IsNullOrEmpty(_env["APP_SENHA"]);
    public string? EmailContato => _salva.EmailContato ?? ExtrairEmail(_env["MELHOR_ENVIO_USER_AGENT"]);
    public DateTimeOffset? AtualizadoEm => _salva.AtualizadoEm;

    public string FonteToken =>
        !string.IsNullOrWhiteSpace(_salva.MelhorEnvioToken) ? "painel"
        : !string.IsNullOrWhiteSpace(_env["MELHOR_ENVIO_TOKEN"]) ? "variável de ambiente" : "nenhuma";

    public string? FinalToken => MelhorEnvio.Token is { Length: > 8 } t ? "…" + t[^6..] : null;

    // ---------------- Senhas ----------------

    public bool VerificarSenhaConsulta(string senha)
    {
        if (!string.IsNullOrEmpty(_salva.SenhaConsultaHash)) return VerificarHash(senha, _salva.SenhaConsultaHash);
        var env = _env["APP_SENHA"];
        return !string.IsNullOrEmpty(env) && IguaisTempoConstante(senha, env);
    }

    public bool VerificarSenhaAdmin(string senha) =>
        AdminConfigurado && VerificarHash(senha, _salva.SenhaAdminHash!);

    public bool VerificarCodigo(string codigo) =>
        CodigoConfiguracao is not null &&
        IguaisTempoConstante(codigo.Trim().ToUpperInvariant(), CodigoConfiguracao);

    // ---------------- Alterações ----------------

    public sealed record Alteracao(
        string? Token, bool RemoverToken, string? Ambiente, string? Email, string? CepOrigem,
        string? SenhaConsulta, bool RemoverSenhaConsulta, string? NovaSenhaAdmin);

    /// <summary>Aplica as alterações (campos nulos ficam como estão). Retorna a lista de erros de validação.</summary>
    public List<string> Alterar(Alteracao a)
    {
        var erros = new List<string>();
        if (a.Ambiente is not null && a.Ambiente is not ("sandbox" or "production"))
            erros.Add("Ambiente deve ser sandbox ou production.");
        if (!string.IsNullOrWhiteSpace(a.Email) && !EmailRegex().IsMatch(a.Email.Trim()))
            erros.Add("Email de contato inválido.");
        if (!string.IsNullOrWhiteSpace(a.CepOrigem) && ViaCepClient.Normalizar(a.CepOrigem) is null)
            erros.Add("CEP de origem inválido: use 8 dígitos.");
        if (!string.IsNullOrEmpty(a.SenhaConsulta) && a.SenhaConsulta.Length < 6)
            erros.Add("A senha de consulta precisa ter pelo menos 6 caracteres.");
        if (!string.IsNullOrEmpty(a.NovaSenhaAdmin) && a.NovaSenhaAdmin.Length < 8)
            erros.Add("A senha de administrador precisa ter pelo menos 8 caracteres.");
        if (!string.IsNullOrWhiteSpace(a.Token) && a.Token.Trim().Length < 20)
            erros.Add("O token parece incompleto. Copie o token inteiro do Melhor Envio.");
        if (erros.Count > 0) return erros;

        lock (_trava)
        {
            if (a.RemoverToken) _salva.MelhorEnvioToken = null;
            else if (!string.IsNullOrWhiteSpace(a.Token)) _salva.MelhorEnvioToken = a.Token.Trim();
            if (a.Ambiente is not null) _salva.MelhorEnvioAmbiente = a.Ambiente;
            if (a.Email is not null) _salva.EmailContato = string.IsNullOrWhiteSpace(a.Email) ? null : a.Email.Trim();
            if (!string.IsNullOrWhiteSpace(a.CepOrigem)) _salva.CepOrigem = ViaCepClient.Normalizar(a.CepOrigem);
            if (a.RemoverSenhaConsulta) _salva.SenhaConsultaHash = null;
            else if (!string.IsNullOrEmpty(a.SenhaConsulta)) _salva.SenhaConsultaHash = Hash(a.SenhaConsulta);
            if (!string.IsNullOrEmpty(a.NovaSenhaAdmin))
            {
                _salva.SenhaAdminHash = Hash(a.NovaSenhaAdmin);
                CodigoConfiguracao = null;
            }
            _salva.AtualizadoEm = DateTimeOffset.UtcNow;
            Gravar();
            Aplicar();
        }
        if (a.SenhaConsulta is not null || a.RemoverSenhaConsulta) EncerrarSessoes("consulta");
        if (_cache is MemoryCache mc) mc.Compact(1.0); // cotações antigas podem ser de outro token/ambiente
        return erros;
    }

    // ---------------- Sessões ----------------

    private readonly ConcurrentDictionary<string, (string Papel, DateTimeOffset Expira)> _sessoes = new();

    public string NovaSessao(string papel, TimeSpan duracao)
    {
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _sessoes[id] = (papel, DateTimeOffset.UtcNow.Add(duracao));
        return id;
    }

    public bool SessaoValida(string? id, string papel)
    {
        if (string.IsNullOrEmpty(id) || !_sessoes.TryGetValue(id, out var s)) return false;
        if (s.Expira < DateTimeOffset.UtcNow) { _sessoes.TryRemove(id, out _); return false; }
        return s.Papel == papel || s.Papel == "admin"; // admin também consulta
    }

    public void EncerrarSessao(string? id) { if (id is not null) _sessoes.TryRemove(id, out _); }

    private void EncerrarSessoes(string papel)
    {
        foreach (var kv in _sessoes.Where(kv => kv.Value.Papel == papel).ToList()) _sessoes.TryRemove(kv.Key, out _);
    }

    // ---------------- Internos ----------------

    private void Aplicar()
    {
        var email = EmailContato;
        MelhorEnvio.Token = _salva.MelhorEnvioToken ?? _env["MELHOR_ENVIO_TOKEN"] ?? "";
        MelhorEnvio.Ambiente = _salva.MelhorEnvioAmbiente ?? _env["MELHOR_ENVIO_ENV"] ?? "sandbox";
        MelhorEnvio.UserAgent = email is not null ? $"{NomeAplicacao} ({email})"
            : _env["MELHOR_ENVIO_USER_AGENT"] ?? $"{NomeAplicacao} (contato@logprint.com.br)";
        MelhorEnvio.CepOrigem = _salva.CepOrigem ?? ViaCepClient.Normalizar(_env["CEP_ORIGEM"]) ?? "13288169";
        MelhorEnvio.BaseUrlOverride = _env["MELHOR_ENVIO_BASE_URL"];
    }

    private ConfigSalva Carregar()
    {
        try
        {
            if (File.Exists(_arquivo))
                return JsonSerializer.Deserialize<ConfigSalva>(File.ReadAllText(_arquivo)) ?? new ConfigSalva();
        }
        catch (Exception e) { _log.LogError(e, "Falha ao ler {Arquivo}", _arquivo); }
        return new ConfigSalva();
    }

    private void Gravar()
    {
        Directory.CreateDirectory(DiretorioDados);
        var tmp = _arquivo + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_salva, new JsonSerializerOptions { WriteIndented = true }));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(tmp, _arquivo, overwrite: true);
    }

    private void TestarPersistencia()
    {
        try
        {
            Directory.CreateDirectory(DiretorioDados);
            var p = Path.Combine(DiretorioDados, ".teste-escrita");
            File.WriteAllText(p, "ok"); File.Delete(p);
            PersistenciaOk = true;
        }
        catch { PersistenciaOk = false; }
    }

    private static string GerarCodigo()
    {
        const string alfabeto = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var b = RandomNumberGenerator.GetBytes(8);
        var s = new string(b.Select(x => alfabeto[x % alfabeto.Length]).ToArray());
        return s[..4] + "-" + s[4..];
    }

    private static string? ExtrairEmail(string? userAgent)
    {
        var m = userAgent is null ? null : EmailRegex().Match(userAgent);
        return m is { Success: true } ? m.Value : null;
    }

    private const int Iteracoes = 100_000;

    private static string Hash(string senha)
    {
        var sal = RandomNumberGenerator.GetBytes(16);
        var h = Rfc2898DeriveBytes.Pbkdf2(senha, sal, Iteracoes, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${Iteracoes}${Convert.ToBase64String(sal)}${Convert.ToBase64String(h)}";
    }

    private static bool VerificarHash(string senha, string armazenado)
    {
        var p = armazenado.Split('$');
        if (p.Length != 4 || !int.TryParse(p[1], out var it)) return false;
        var sal = Convert.FromBase64String(p[2]);
        var esperado = Convert.FromBase64String(p[3]);
        var h = Rfc2898DeriveBytes.Pbkdf2(senha, sal, it, HashAlgorithmName.SHA256, esperado.Length);
        return CryptographicOperations.FixedTimeEquals(h, esperado);
    }

    private static bool IguaisTempoConstante(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));

    [GeneratedRegex(@"[^\s@()<>]+@[^\s@()<>]+\.[^\s@()<>]+")]
    private static partial Regex EmailRegex();
}
