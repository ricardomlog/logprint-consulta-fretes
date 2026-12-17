using LogPrint.Fretes.Models;

namespace LogPrint.Fretes.Services;

public sealed class ConsultaInvalidaException(string msg) : Exception(msg);

/// <summary>Junta a tabela de parceiros e o Melhor Envio numa única resposta.</summary>
public sealed class ConsultaService(
    TabelaFretesService tabela, ViaCepClient viaCep, MelhorEnvioClient melhorEnvio, MelhorEnvioOptions meOpt,
    CorreiosImpressoService correios)
{
    public async Task<ConsultaResponse> ConsultarAsync(ConsultaRequest req, CancellationToken ct)
    {
        if (req.PesoKg <= 0) throw new ConsultaInvalidaException("Informe o peso em kg.");
        var raio = Math.Clamp(req.RaioKm <= 0 ? 30 : req.RaioKm, 1, 300);

        // 1. Destino: pelo CEP (ViaCEP → código IBGE) ou pelo código IBGE escolhido na lista.
        var cep = ViaCepClient.Normalizar(req.Cep);
        int? ibge = req.Ibge;
        if (cep is not null)
        {
            var end = await viaCep.BuscarAsync(cep, ct)
                      ?? throw new ConsultaInvalidaException($"CEP {req.Cep} não encontrado.");
            ibge = end.Ibge;
        }
        else if (!string.IsNullOrWhiteSpace(req.Cep))
            throw new ConsultaInvalidaException("CEP inválido: use 8 dígitos.");

        if (ibge is null || !tabela.Municipios.TryGetValue(ibge.Value, out var mun))
            throw new ConsultaInvalidaException("Informe a cidade de destino ou o CEP.");

        var destino = new Destino(mun.Ibge, mun.Nome, mun.Uf, mun.Lat, mun.Lon, cep,
            Geo.DistanciaKm(Geo.OrigemLat, Geo.OrigemLon, mun.Lat, mun.Lon));

        // 2. Tabela de parceiros.
        var tab = tabela.Buscar(mun, req.PesoKg, raio);

        // 3. Melhor Envio (encomendas).
        var caixa = req.Caixa ?? new Caixa();
        var me = await CotarMelhorEnvioAsync(cep, req, caixa, ct);

        // 4. Correios · contrato de impressos (só livros, apostilas e afins).
        var cor = correios.Calcular(req.PesoKg, req.Produto, caixa.PesoMaxKg, req.LimiteMelhorEnvioKg);

        return new ConsultaResponse(destino, req.PesoKg, raio, tab, me, cor, Comparar(tab, me, cor));
    }

    private async Task<ResultadoMelhorEnvio> CotarMelhorEnvioAsync(string? cep, ConsultaRequest req, Caixa caixa, CancellationToken ct)
    {
        var amb = meOpt.Ambiente;
        if (cep is null)
            return new(false, "Informe o CEP de destino para cotar no Melhor Envio.", amb, null, []);
        if (req.PesoKg > req.LimiteMelhorEnvioKg)
            return new(false, $"Peso acima de {req.LimiteMelhorEnvioKg:0} kg: carga fechada, vale a tabela de parceiros.", amb, null, []);
        if (!meOpt.Configurado)
            return new(false, "Token do Melhor Envio não configurado. Cadastre na área administrativa (/admin.html).", amb, null, []);

        if (req.Volumes is { Count: > 0 } lista)
        {
            if (lista.Count > 100 || lista.Any(x => x.ComprimentoCm <= 0 || x.LarguraCm <= 0 || x.AlturaCm <= 0 || x.PesoKg <= 0 || x.Quantidade < 1))
                return new(false, "Volumes inválidos: cada volume precisa de medidas, peso e quantidade maiores que zero.", amb, null, []);
            var qtd = lista.Sum(x => x.Quantidade);
            var resumo = new VolumesMelhorEnvio(qtd, Math.Round(lista.Sum(x => x.PesoKg * x.Quantidade) / qtd, 2),
                new Caixa(lista[0].ComprimentoCm, lista[0].LarguraCm, lista[0].AlturaCm, lista.Max(x => x.PesoKg)), lista);
            var (sv, er) = await melhorEnvio.CotarVolumesAsync(cep, lista, req.ValorDeclarado, ct);
            return new(er is null, er, amb, resumo, sv);
        }

        var vol = MelhorEnvioClient.Volumes(req.PesoKg, caixa);
        var (servicos, erro) = await melhorEnvio.CotarAsync(cep, vol, req.ValorDeclarado, ct);
        return new(erro is null, erro, amb, vol, servicos);
    }

    private static MelhorOpcao? Comparar(ResultadoTabela tab, ResultadoMelhorEnvio me, ResultadoCorreios cor)
    {
        var candidatos = new List<MelhorOpcao>();

        var esc = tab.Opcoes.FirstOrDefault(o => o.Ibge == tab.EscolhidaIbge);
        if (esc is not null)
        {
            var veiculo = esc.Cotacao.Classe[(esc.Cotacao.Classe.IndexOf(" - ", StringComparison.Ordinal) + 3)..];
            candidatos.Add(new MelhorOpcao("tabela",
                $"{esc.Cotacao.TransportadoraRecomendada} · {veiculo}",
                esc.Cotacao.MelhorPreco,
                esc.DistanciaKm > 0 ? $"Referência de {esc.Cidade}/{esc.Uf}, a {esc.DistanciaKm:0} km" : null));
        }

        var s = me.Servicos.FirstOrDefault(x => x.Erro is null && x.Preco is not null);
        if (s is not null)
            candidatos.Add(new MelhorOpcao("melhorEnvio",
                $"{s.Transportadora} {s.Servico}".Trim(), s.Preco!.Value,
                s.PrazoDias is null ? null : $"Prazo de {s.PrazoDias} dia(s) úteis"));

        var c = cor.Opcoes.Where(o => o.Total is not null && o.Erro is null).OrderBy(o => o.Total).FirstOrDefault();
        if (c is not null)
            candidatos.Add(new MelhorOpcao("correios", $"Correios {c.Nome}", c.Total!.Value,
                (c.ComRegistro ? "Com registro" : "Sem registro")
                + (c.Observacao is null ? "" : " · " + c.Observacao)));

        return candidatos.OrderBy(x => x.Preco).FirstOrDefault();
    }
}
