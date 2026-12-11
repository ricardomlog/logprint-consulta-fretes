using System.Text.Json;
using LogPrint.Fretes.Models;

namespace LogPrint.Fretes.Services;

/// <summary>
/// Opção 3: contrato dos Correios para impressos (livros, apostilas e afins).
/// Preço por objeto = faixa até 1 kg; acima disso, preço de 1 kg + adicional por kg ou fração, até o peso máximo do objeto.
/// A tabela padrão está em Data/correios-impresso.json; a editada no painel fica em DATA_DIR/correios-impresso.json.
/// </summary>
public sealed class CorreiosImpressoService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _arquivoEditado;
    private readonly object _trava = new();

    public TabelaCorreios Tabela { get; private set; }
    public bool Editada { get; private set; }

    public CorreiosImpressoService(IWebHostEnvironment env, ConfiguracaoService cfg, ILogger<CorreiosImpressoService> log)
    {
        _arquivoEditado = Path.Combine(cfg.DiretorioDados, "correios-impresso.json");
        var padrao = Path.Combine(env.ContentRootPath, "Data", "correios-impresso.json");
        Tabela = JsonSerializer.Deserialize<TabelaCorreios>(File.ReadAllText(padrao), Json)!;
        try
        {
            if (File.Exists(_arquivoEditado))
            {
                Tabela = JsonSerializer.Deserialize<TabelaCorreios>(File.ReadAllText(_arquivoEditado), Json)!;
                Editada = true;
            }
        }
        catch (Exception e) { log.LogError(e, "Falha ao ler {Arquivo}; usando a tabela padrão.", _arquivoEditado); }
    }

    public ResultadoCorreios Calcular(decimal pesoKg, string? produto, decimal pesoMaxCaixaKg, decimal limiteKg)
    {
        var t = Tabela;
        var nomeProduto = t.Produtos.FirstOrDefault(p => p.Id == produto)?.Nome;
        ResultadoCorreios Nao(string motivo) => new(false, motivo, t.Nome, t.Vigencia, nomeProduto, 0, 0, []);

        if (string.IsNullOrWhiteSpace(produto) || nomeProduto is null)
            return Nao("Informe o tipo de produto: o contrato de impressos só aceita livros, apostilas e afins.");
        if (!t.Modalidades.Any(m => m.ProdutosAceitos.Contains(produto)))
            return Nao($"{nomeProduto}: o contrato de impressos dos Correios não aceita esse tipo de produto.");
        if (pesoKg > limiteKg)
            return Nao($"Peso acima de {limiteKg:0} kg: carga fechada, vale a tabela de parceiros.");

        // Divide o peso em objetos iguais, respeitando o limite do contrato e o da caixa padrão.
        var maxObj = Math.Min(t.PesoMaxObjetoKg, pesoMaxCaixaKg > 0 ? pesoMaxCaixaKg : t.PesoMaxObjetoKg);
        var objetos = (int)Math.Max(1, Math.Ceiling(pesoKg / maxObj));
        var pesoObj = pesoKg / objetos;
        var gramas = (int)Math.Ceiling(pesoObj * 1000);

        var opcoes = new List<OpcaoCorreios>();
        for (var i = 0; i < t.Modalidades.Count; i++)
        {
            var m = t.Modalidades[i];
            m.Observacoes.TryGetValue(produto, out var obs);
            if (!m.ProdutosAceitos.Contains(produto))
            {
                opcoes.Add(new(m.Id, m.Nome, m.Codigo, m.ComRegistro, null, null, $"Não aceita {nomeProduto.ToLowerInvariant()}.", null));
                continue;
            }
            var (preco, erro) = PrecoObjeto(i, gramas);
            opcoes.Add(new(m.Id, m.Nome, m.Codigo, m.ComRegistro, preco,
                preco is null ? null : Math.Round(preco.Value * objetos, 2), erro, obs));
        }

        return new(true, null, t.Nome, t.Vigencia, nomeProduto, objetos, Math.Round(pesoObj, 3),
            opcoes.OrderBy(o => o.Total is null ? 1 : 0).ThenBy(o => o.Total).ToList());
    }

    private (decimal? Preco, string? Erro) PrecoObjeto(int modalidade, int gramas)
    {
        var t = Tabela;
        var faixa = t.Faixas.FirstOrDefault(f => f.AteGramas >= gramas);
        if (faixa is not null)
        {
            var p = faixa.Precos.ElementAtOrDefault(modalidade);
            return p is null ? (null, "Preço dessa faixa não cadastrado.") : (p, null);
        }

        var ultima = t.Faixas.OrderBy(f => f.AteGramas).Last();
        var baseP = ultima.Precos.ElementAtOrDefault(modalidade);
        var adicional = t.Modalidades[modalidade].AdicionalPorKg;
        if (baseP is null) return (null, "Preço da última faixa não cadastrado.");
        if (adicional is null) return (null, "Valor do kg adicional não cadastrado (área administrativa).");
        var kgExtra = (int)Math.Ceiling((gramas - ultima.AteGramas) / 1000m);
        return (baseP + kgExtra * adicional, null);
    }

    /// <summary>Valida e grava a tabela editada no painel. Retorna os erros (vazio = gravou).</summary>
    public List<string> Salvar(TabelaCorreios nova)
    {
        var erros = new List<string>();
        if (!DateOnly.TryParse(nova.Vigencia, out _)) erros.Add("Vigência inválida.");
        if (nova.PesoMaxObjetoKg is <= 0 or > 30) erros.Add("Peso máximo por objeto deve ficar entre 0 e 30 kg.");
        if (nova.Modalidades.Count != Tabela.Modalidades.Count) erros.Add("Número de modalidades diferente da tabela.");
        if (nova.Faixas.Count == 0) erros.Add("A tabela precisa de faixas.");
        if (nova.Faixas.Zip(nova.Faixas.Skip(1)).Any(p => p.First.AteGramas >= p.Second.AteGramas))
            erros.Add("As faixas precisam estar em ordem crescente de peso.");
        if (nova.Faixas.Any(f => f.Precos.Count != nova.Modalidades.Count || f.Precos.Any(p => p is < 0)))
            erros.Add("Cada faixa precisa de um preço (ou vazio) por modalidade, sem valores negativos.");
        if (nova.Modalidades.Any(m => m.AdicionalPorKg is < 0)) erros.Add("Adicional por kg não pode ser negativo.");
        if (erros.Count > 0) return erros;

        // Só valores numéricos e vigência mudam pelo painel; nomes, códigos e regras de produto vêm da tabela atual.
        lock (_trava)
        {
            var t = JsonSerializer.Deserialize<TabelaCorreios>(JsonSerializer.Serialize(Tabela, Json), Json)!;
            t.Vigencia = nova.Vigencia;
            t.PesoMaxObjetoKg = nova.PesoMaxObjetoKg;
            for (var i = 0; i < t.Modalidades.Count; i++) t.Modalidades[i].AdicionalPorKg = nova.Modalidades[i].AdicionalPorKg;
            t.Faixas = nova.Faixas;
            Directory.CreateDirectory(Path.GetDirectoryName(_arquivoEditado)!);
            File.WriteAllText(_arquivoEditado + ".tmp", JsonSerializer.Serialize(t, Json));
            File.Move(_arquivoEditado + ".tmp", _arquivoEditado, overwrite: true);
            Tabela = t;
            Editada = true;
        }
        return erros;
    }
}
