using System.Text.Json;

namespace LogPrint.Fretes.Services;

public sealed record EnderecoCep(string Cep, string Cidade, string Uf, int Ibge, string Logradouro = "", string Bairro = "");

/// <summary>Consulta pública e gratuita do ViaCEP: CEP → cidade, UF e código IBGE.</summary>
public sealed class ViaCepClient(HttpClient http, IConfiguration cfg)
{
    private string BaseUrl => (cfg["VIACEP_BASE_URL"] ?? "https://viacep.com.br").TrimEnd('/');

    public static string? Normalizar(string? cep)
    {
        var d = new string((cep ?? "").Where(char.IsDigit).ToArray());
        return d.Length == 8 ? d : null;
    }

    public async Task<EnderecoCep?> BuscarAsync(string cep, CancellationToken ct)
    {
        var c = Normalizar(cep);
        if (c is null) return null;
        using var resp = await http.GetAsync($"{BaseUrl}/ws/{c}/json/", ct);
        if (!resp.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var r = doc.RootElement;
        if (r.TryGetProperty("erro", out _)) return null;
        if (!int.TryParse(r.GetProperty("ibge").GetString(), out var ibge)) return null;
        string Txt(string p) => r.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        return new EnderecoCep(c, Txt("localidade"), Txt("uf"), ibge, Txt("logradouro"), Txt("bairro"));
    }
}
