namespace LogPrint.Fretes.Models;

// ---------- Entrada ----------

public sealed record Caixa(decimal ComprimentoCm = 40, decimal LarguraCm = 30, decimal AlturaCm = 30, decimal PesoMaxKg = 20);

/// <summary>Um volume como no Melhor Envio: medidas, peso de cada caixa e quantas caixas iguais.</summary>
public sealed record VolumeRequest(decimal ComprimentoCm, decimal LarguraCm, decimal AlturaCm, decimal PesoKg, int Quantidade = 1);

public sealed record ConsultaRequest(
    int? Ibge,
    string? Cep,
    decimal PesoKg,
    double RaioKm = 30,
    Caixa? Caixa = null,
    decimal ValorDeclarado = 0,
    decimal LimiteMelhorEnvioKg = 300,
    string? Produto = "livros",
    List<VolumeRequest>? Volumes = null);

// ---------- Saída ----------

public sealed record Destino(int Ibge, string Nome, string Uf, double Lat, double Lon, string? Cep, double DistanciaVinhedoKm);

public sealed record OpcaoTabela(
    int Ibge, string Cidade, string Uf, double Lat, double Lon,
    double DistanciaKm,
    bool VeiculoAcima,
    Cotacao Cotacao);

public sealed record PontoRadar(int Ibge, string Cidade, double Lat, double Lon, double DistanciaKm);

/// <summary>Status: "exata", "proxima", "cotar" ou "acima" (peso maior que uma carreta).</summary>
public sealed record ResultadoTabela(
    string Status,
    string? ClasseNecessaria,
    int? CapacidadeNecessariaKg,
    List<OpcaoTabela> Opcoes,
    List<PontoRadar> OutrasNoRaio,
    int? EscolhidaIbge,
    int? MaisBarataIbge,
    bool CidadeNaBase,
    int? CapacidadeMaxCidadeKg,
    PontoRadar? CotadaMaisProxima,
    string TextoPedidoCotacao);

public sealed record ServicoMelhorEnvio(int? Id, string Transportadora, string Servico, decimal? Preco, int? PrazoDias, string? Erro);

public sealed record VolumesMelhorEnvio(int Quantidade, decimal PesoPorVolumeKg, Caixa Caixa, List<VolumeRequest>? Lista = null);

public sealed record ResultadoMelhorEnvio(
    bool Consultado,
    string? Motivo,
    string Ambiente,
    VolumesMelhorEnvio? Volumes,
    List<ServicoMelhorEnvio> Servicos);

public sealed record MelhorOpcao(string Fonte, string Descricao, decimal Preco, string? Observacao);

public sealed record ConsultaResponse(
    Destino Destino,
    decimal PesoKg,
    double RaioKm,
    ResultadoTabela Tabela,
    ResultadoMelhorEnvio MelhorEnvio,
    ResultadoCorreios Correios,
    MelhorOpcao? MelhorOpcao);
