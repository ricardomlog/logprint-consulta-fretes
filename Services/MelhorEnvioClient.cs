using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LogPrint.Fretes.Models;
using Microsoft.Extensions.Caching.Memory;

namespace LogPrint.Fretes.Services;

/// <summary>Configuração lida das variáveis de ambiente (ver .env.example).</summary>
public sealed class MelhorEnvioOptions
{
    public string Token { get; set; } = "";
    public string Ambiente { get; set; } = "sandbox"; // sandbox | production
    public string UserAgent { get; set; } = "LogPrint Consulta de Fretes (contato@logprint.com.br)";
    public string CepOrigem { get; set; } = "13288169";

    /// <summary>Opcional: sobrescreve o endereço base (testes com servidor simulado).</summary>
    public string? BaseUrlOverride { get; set; }

    public bool Configurado => !string.IsNullOrWhiteSpace(Token);
    public string BaseUrl => !string.IsNullOrWhiteSpace(BaseUrlOverride) ? BaseUrlOverride.TrimEnd('/') : Ambiente.Equals("production", StringComparison.OrdinalIgnoreCase)
        ? "https://melhorenvio.com.br"
        : "https://sandbox.melhorenvio.com.br";
}

/// <summary>
/// Cliente do cálculo de fretes do Melhor Envio (POST /api/v2/me/shipment/calculate).
/// O peso total é dividido em caixas iguais da caixa padrão e enviado como "products" com quantity.
/// </summary>
public sealed class MelhorEnvioClient(HttpClient http, MelhorEnvioOptions opt, IMemoryCache cache, ILogger<MelhorEnvioClient> log)
{
    public static VolumesMelhorEnvio Volumes(decimal pesoKg, Caixa caixa)
    {
        var qtd = (int)Math.Max(1, Math.Ceiling(pesoKg / Math.Max(0.1m, caixa.PesoMaxKg)));
        return new VolumesMelhorEnvio(qtd, Math.Round(pesoKg / qtd, 2), caixa);
    }

    public Task<(List<ServicoMelhorEnvio> Servicos, string? Erro)> CotarAsync(
        string cepDestino, VolumesMelhorEnvio v, decimal valorDeclarado, CancellationToken ct, bool usarCache = true) =>
        CotarVolumesAsync(cepDestino,
            v.Lista ?? [new VolumeRequest(v.Caixa.ComprimentoCm, v.Caixa.LarguraCm, v.Caixa.AlturaCm, v.PesoPorVolumeKg, v.Quantidade)],
            valorDeclarado, ct, usarCache);

    /// <summary>Cota uma lista de volumes (cada um com medidas, peso e quantidade), como a tela de volumes do Melhor Envio.</summary>
    public async Task<(List<ServicoMelhorEnvio> Servicos, string? Erro)> CotarVolumesAsync(
        string cepDestino, List<VolumeRequest> volumes, decimal valorDeclarado, CancellationToken ct, bool usarCache = true)
    {
        if (!opt.Configurado) return ([], "Token do Melhor Envio não configurado (área administrativa).");

        var inv = CultureInfo.InvariantCulture;
        var chave = string.Join('|', opt.Ambiente, cepDestino, valorDeclarado.ToString(inv),
            string.Join(';', volumes.Select(x => string.Join(',', x.ComprimentoCm.ToString(inv), x.LarguraCm.ToString(inv),
                x.AlturaCm.ToString(inv), x.PesoKg.ToString(inv), x.Quantidade))));
        if (usarCache && cache.TryGetValue(chave, out List<ServicoMelhorEnvio>? emCache) && emCache is not null) return (emCache, null);

        var pesoTotal = volumes.Sum(x => x.PesoKg * x.Quantidade);
        var corpo = new
        {
            from = new { postal_code = opt.CepOrigem },
            to = new { postal_code = cepDestino },
            products = volumes.Select((x, i) => new
            {
                id = $"volume-{i + 1}",
                width = x.LarguraCm,
                height = x.AlturaCm,
                length = x.ComprimentoCm,
                weight = x.PesoKg,
                // seguro rateado pelo peso de cada volume
                insurance_value = pesoTotal > 0 ? Math.Round(valorDeclarado * x.PesoKg / pesoTotal, 2) : 0,
                quantity = x.Quantidade,
            }).ToArray(),
            options = new { receipt = false, own_hand = false },
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{opt.BaseUrl}/api/v2/me/shipment/calculate")
        {
            Content = new StringContent(JsonSerializer.Serialize(corpo), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", opt.Token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.TryAddWithoutValidation("User-Agent", opt.UserAgent);

        using var resp = await http.SendAsync(req, ct);
        var texto = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            log.LogWarning("Melhor Envio {Status}: {Corpo}", (int)resp.StatusCode, Truncar(texto));
            return ([], $"Melhor Envio respondeu {(int)resp.StatusCode}: {MensagemDeErro(texto)}");
        }

        var lista = Interpretar(texto);
        cache.Set(chave, lista, TimeSpan.FromMinutes(30));
        return (lista, null);
    }

    /// <summary>Converte a resposta (array de serviços) num formato simples.</summary>
    public static List<ServicoMelhorEnvio> Interpretar(string json)
    {
        var lista = new List<ServicoMelhorEnvio>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return lista;
        foreach (var s in doc.RootElement.EnumerateArray())
        {
            lista.Add(new ServicoMelhorEnvio(
                Int(s, "id"),
                s.TryGetProperty("company", out var co) && co.ValueKind == JsonValueKind.Object ? Str(co, "name") ?? "" : "",
                Str(s, "name") ?? "",
                Dec(s, "custom_price") ?? Dec(s, "price"),
                Int(s, "custom_delivery_time") ?? Int(s, "delivery_time"),
                Str(s, "error")));
        }
        return lista
            .OrderBy(x => x.Erro is null ? 0 : 1)
            .ThenBy(x => x.Preco ?? decimal.MaxValue)
            .ToList();
    }

    private static string? Str(JsonElement e, string p) =>
        e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement e, string p)
    {
        if (!e.TryGetProperty(p, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out i)) return i;
        return null;
    }

    private static decimal? Dec(JsonElement e, string p)
    {
        if (!e.TryGetProperty(p, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDecimal();
        if (v.ValueKind == JsonValueKind.String &&
            decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d)) return d;
        return null;
    }

    private static string MensagemDeErro(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                return m.GetString() ?? "erro";
        }
        catch (JsonException) { }
        return Truncar(json);
    }

    private static string Truncar(string s) => s.Length > 300 ? s[..300] + "…" : s;
}
