namespace LogPrint.Fretes.Models;

/// <summary>Tabela do contrato dos Correios para impressos (Data/correios-impresso.json, editável no painel).</summary>
public sealed class TabelaCorreios
{
    public string Nome { get; set; } = "";
    public string Vigencia { get; set; } = "";
    public decimal PesoMaxObjetoKg { get; set; } = 10;
    public List<ProdutoImpresso> Produtos { get; set; } = [];
    public List<ModalidadeCorreios> Modalidades { get; set; } = [];
    /// <summary>Faixas de peso por objeto; Precos[i] corresponde a Modalidades[i].</summary>
    public List<FaixaCorreios> Faixas { get; set; } = [];
}

public sealed class ProdutoImpresso
{
    public string Id { get; set; } = "";
    public string Nome { get; set; } = "";
}

public sealed class ModalidadeCorreios
{
    public string Id { get; set; } = "";
    public string Nome { get; set; } = "";
    public string Codigo { get; set; } = "";
    public bool ComRegistro { get; set; }
    public List<string> ProdutosAceitos { get; set; } = [];
    /// <summary>Preço por kg ou fração acima de 1 kg (até o peso máximo do objeto). Nulo = não cadastrado.</summary>
    public decimal? AdicionalPorKg { get; set; }
    /// <summary>Avisos por produto (ex.: restrição do material didático no Registro Módico).</summary>
    public Dictionary<string, string> Observacoes { get; set; } = [];
}

public sealed class FaixaCorreios
{
    public int AteGramas { get; set; }
    public List<decimal?> Precos { get; set; } = [];
}

public sealed record OpcaoCorreios(
    string Id, string Nome, string Codigo, bool ComRegistro,
    decimal? PrecoPorObjeto, decimal? Total, string? Erro, string? Observacao);

public sealed record ResultadoCorreios(
    bool Aplicavel, string? Motivo, string Nome, string Vigencia, string? Produto,
    int Objetos, decimal PesoPorObjetoKg, List<OpcaoCorreios> Opcoes);
