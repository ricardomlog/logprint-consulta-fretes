# Consulta de fretes — Log&Print

ASP.NET Core (.NET 10, Minimal API), sem pacotes NuGet externos. Junta duas fontes:

1. **Tabela de parceiros** (`Data/fretes.json`): cotações de lotação por cidade × faixa de veículo.
   Cidade exata → cidades cotadas no raio (linha reta, padrão 30 km) → pedido de cotação.
2. **Melhor Envio** (API): encomendas (Correios, Jadlog etc.) para pesos menores, a partir do CEP.

## Estrutura

```
Program.cs                      rotas, configuração, senha da API
Models/Dados.cs                 Municipio, Cotacao, faixas de veículo
Models/Consulta.cs              contratos de entrada e saída da API
Services/TabelaFretesService.cs motor da tabela (raio, faixa, escolha)
Services/MelhorEnvioClient.cs   POST /api/v2/me/shipment/calculate + cache de 30 min
Services/ViaCepClient.cs        CEP → cidade, UF, código IBGE
Services/ConsultaService.cs     orquestra tudo e escolhe a melhor opção
Services/Geo.cs                 Haversine e dados da origem (Vinhedo)
Data/municipios.json            5.571 municípios IBGE com lat/lon
Data/fretes.json                base da tabela de parceiros
wwwroot/index.html              página de consulta (só chama a API)
scripts/atualizar_base.py       regera Data/fretes.json a partir da planilha
```

## Variáveis de ambiente

| Variável | Para quê |
|---|---|
| `APP_SENHA` | Senha da página/API. Recomendado: sem ela, os preços dos parceiros ficam abertos. |
| `MELHOR_ENVIO_TOKEN` | Token da Área Dev do Melhor Envio. |
| `MELHOR_ENVIO_ENV` | `sandbox` (padrão) ou `production`. O token tem que ser do mesmo ambiente. |
| `MELHOR_ENVIO_USER_AGENT` | Obrigatório pelo Melhor Envio: `Nome da aplicação (email@contato)`. |
| `CEP_ORIGEM` | Padrão `13288169` (Vinhedo). |
| `PORT` | Porta HTTP (o Railway define sozinho). Padrão 8080. |

## API

| Rota | Descrição |
|---|---|
| `GET /api/health` | Status, ambiente do Melhor Envio, tamanho da base. Aberta. |
| `GET /api/municipios` | `[ibge, nome, uf, temCotacao]` para autocompletar. |
| `GET /api/cep/{cep}` | Cidade e IBGE pelo ViaCEP. |
| `POST /api/frete/consultar` | Consulta completa (ver abaixo). |

Todas as rotas exceto `/api/health` exigem o cabeçalho `X-Senha` quando `APP_SENHA` está definida.

```json
POST /api/frete/consultar
{
  "cep": "13186000",            // ou "ibge": 3519071
  "pesoKg": 120,
  "raioKm": 30,
  "caixa": { "comprimentoCm": 40, "larguraCm": 30, "alturaCm": 30, "pesoMaxKg": 20 },
  "valorDeclarado": 1500,
  "limiteMelhorEnvioKg": 300
}
```

A resposta traz `destino`, `tabela` (status `exata` | `proxima` | `cotar` | `acima`, opções no raio, texto do pedido de cotação), `melhorEnvio` (serviços com preço, prazo ou erro) e `melhorOpcao`.

Regras do Melhor Envio: só é consultado com CEP e peso até `limiteMelhorEnvioKg`. O peso é dividido em caixas iguais (`ceil(peso / pesoMaxKg)`) e enviado como `products` com `quantity`. O preço usado é `custom_price` (com os descontos da conta), senão `price`.

## Rodar local

```bash
cp .env.example .env    # preencha; o .NET não lê .env sozinho: exporte as variáveis ou use o painel do Railway
dotnet run
```

## Deploy (Railway)

O `Dockerfile` na raiz é detectado automaticamente. Defina as variáveis acima no serviço.

## Atualizar a tabela de parceiros

```bash
pip install openpyxl
python scripts/atualizar_base.py Fretes_Metrics_....xlsx
```

Se aparecer cidade sem correspondência no IBGE, corrija a grafia na planilha ou inclua em `ALIAS` no script.
