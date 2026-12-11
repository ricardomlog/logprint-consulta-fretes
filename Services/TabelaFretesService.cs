using System.Globalization;
using System.Text.Json;
using LogPrint.Fretes.Models;

namespace LogPrint.Fretes.Services;

/// <summary>
/// Motor da tabela de parceiros: cidade exata → raio em linha reta → pedido de cotação.
/// Carrega Data/fretes.json e Data/municipios.json uma vez (singleton).
/// </summary>
public sealed class TabelaFretesService
{
    public BaseFretes Base { get; }
    public IReadOnlyDictionary<int, Municipio> Municipios { get; }
    private readonly Dictionary<int, List<Cotacao>> _porCidade;

    public TabelaFretesService(IWebHostEnvironment env)
    {
        var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var dir = Path.Combine(env.ContentRootPath, "Data");
        Base = JsonSerializer.Deserialize<BaseFretes>(File.ReadAllText(Path.Combine(dir, "fretes.json")), opts)!;
        var lista = JsonSerializer.Deserialize<List<Municipio>>(File.ReadAllText(Path.Combine(dir, "municipios.json")), opts)!;
        Municipios = lista.ToDictionary(m => m.Ibge);
        _porCidade = Base.Cotacoes.GroupBy(c => c.Ibge)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.CapacidadeKg).ToList());
    }

    public int CidadesComCotacao => _porCidade.Count;
    public IEnumerable<int> IbgesComCotacao => _porCidade.Keys;

    /// <summary>Menor faixa cotada na cidade que comporta o peso.</summary>
    private Cotacao? Escolher(int ibge, decimal pesoKg) =>
        _porCidade.TryGetValue(ibge, out var l) ? l.FirstOrDefault(c => c.CapacidadeKg >= pesoKg) : null;

    public ResultadoTabela Buscar(Municipio destino, decimal pesoKg, double raioKm)
    {
        var faixa = Faixas.Para(pesoKg);
        var naBase = _porCidade.TryGetValue(destino.Ibge, out var daCidade);

        var opcoes = new List<OpcaoTabela>();
        var outras = new List<PontoRadar>();
        PontoRadar? maisProxima = null;

        foreach (var ibge in _porCidade.Keys)
        {
            var m = Municipios[ibge];
            var d = ibge == destino.Ibge ? 0 : Geo.DistanciaKm(destino.Lat, destino.Lon, m.Lat, m.Lon);
            if (ibge != destino.Ibge && (maisProxima is null || d < maisProxima.DistanciaKm))
                maisProxima = new PontoRadar(ibge, m.NomeUf, m.Lat, m.Lon, d);
            if (d > raioKm) continue;

            var c = faixa is null ? null : Escolher(ibge, pesoKg);
            if (c is null) { outras.Add(new PontoRadar(ibge, m.NomeUf, m.Lat, m.Lon, d)); continue; }
            opcoes.Add(new OpcaoTabela(ibge, m.Nome, m.Uf, m.Lat, m.Lon, d, c.CapacidadeKg > faixa!.Value.CapacidadeKg, c));
        }

        opcoes = opcoes.OrderBy(o => o.DistanciaKm).ThenBy(o => o.Cotacao.MelhorPreco).ToList();

        string status = faixa is null ? "acima"
            : opcoes.Any(o => o.Ibge == destino.Ibge) ? "exata"
            : opcoes.Count > 0 ? "proxima" : "cotar";

        // Destaque: cidade exata; senão a mais próxima com o veículo certo; senão a mais próxima.
        var escolhida = opcoes.FirstOrDefault(o => o.Ibge == destino.Ibge)
                        ?? opcoes.FirstOrDefault(o => !o.VeiculoAcima)
                        ?? opcoes.FirstOrDefault();
        var maisBarata = opcoes.OrderBy(o => o.Cotacao.MelhorPreco).FirstOrDefault();

        return new ResultadoTabela(
            status, faixa?.Nome, faixa?.CapacidadeKg, opcoes, outras,
            escolhida?.Ibge, maisBarata?.Ibge, naBase,
            naBase ? daCidade!.Max(c => c.CapacidadeKg) : null,
            maisProxima,
            TextoPedido(destino, pesoKg, faixa?.Nome));
    }

    public static string TextoPedido(Municipio destino, decimal pesoKg, string? classe)
    {
        var pt = new NumberFormatInfo { NumberGroupSeparator = ".", NumberDecimalSeparator = "," };
        var veiculo = classe is null
            ? "acima de 27.000 kg (carreta) – avaliar mais de um veículo"
            : classe[(classe.IndexOf(" - ", StringComparison.Ordinal) + 3)..];
        return string.Join('\n',
            "Solicitação de cotação de frete",
            $"Origem: {Geo.OrigemNome} – {Geo.OrigemEndereco}",
            $"Destino: {destino.NomeUf}",
            $"Peso: {pesoKg.ToString("N0", pt)} kg",
            $"Veículo: {veiculo}");
    }
}
