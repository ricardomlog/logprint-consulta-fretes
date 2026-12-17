# Consulta de fretes — Log&Print

ASP.NET Core (.NET 10, Minimal API), sem pacotes NuGet externos. Junta três fontes:

1. **Tabela de parceiros** (`Data/fretes.json`): cotações de lotação por cidade × faixa de veículo.
   Cidade exata → cidades cotadas no raio (linha reta, padrão 30 km) → pedido de cotação.
2. **Melhor Envio** (API): encomendas (Correios, Jadlog etc.) para pesos menores, a partir do CEP.
3. **Correios · contrato de impressos** (`Data/correios-impresso.json`): Impresso Nacional e Registro Módico,
   um único envio de até 10 kg (limite do contrato; acima disso a opção não se aplica), faixas até 1 kg + kg adicional. Só para livros, apostilas e afins; o Registro
   Módico aceita apenas livros e material didático. A tabela é editável no painel (vigência, preços, kg adicional)
   e a versão editada fica em `DATA_DIR/correios-impresso.json`.

## Estrutura

```
Program.cs                      rotas, configuração, senha da API
Models/Dados.cs                 Municipio, Cotacao, faixas de veículo
Models/Consulta.cs              contratos de entrada e saída da API
Services/TabelaFretesService.cs motor da tabela (raio, faixa, escolha)
Services/MelhorEnvioClient.cs   POST /api/v2/me/shipment/calculate + cache de 30 min
Services/ViaCepClient.cs        CEP → cidade, UF, código IBGE
Services/ConsultaService.cs     orquestra tudo e escolhe a melhor opção
Services/CorreiosImpressoService.cs  contrato de impressos dos Correios
Services/ConfiguracaoService.cs painel: config.json, senhas (hash) e sessões
Services/Geo.cs                 Haversine e dados da origem (Vinhedo)
Data/municipios.json            5.571 municípios IBGE com lat/lon
Data/fretes.json                base da tabela de parceiros
wwwroot/index.html              simulação da etapa 3 · Logística do LogHub (FOB/CIF, entrega única ou dividida,
                                fracionado ou dedicado, peso e embalagem, cotação por entrega, resumo)
wwwroot/consulta.html           consulta avulsa (cidade/CEP + peso)
wwwroot/admin.html              área administrativa
scripts/atualizar_base.py       regera Data/fretes.json a partir da planilha
```

## Área administrativa (`/admin.html`)

Token, ambiente e email do Melhor Envio, CEP de origem, senha da consulta e senha do administrador são
cadastrados pela página `/admin.html` e gravados em `DATA_DIR/config.json` (no Railway, volume em `/data`).
As senhas ficam com hash PBKDF2-SHA256; o token nunca é devolvido inteiro pela API.

- **Primeiro acesso:** enquanto não existe senha de administrador, o servidor escreve nos logs a linha
  `Código de primeiro acesso: XXXX-XXXX`. Esse código cria a senha do administrador (um novo código a cada reinício).
- **Prioridade:** valor do painel → variável de ambiente → padrão. As variáveis abaixo continuam valendo como reserva.
- **Login:** `/api/login` e `/api/admin/login` devolvem uma sessão (cabeçalho `X-Sessao`), 12 h para consulta e 4 h para admin.
  Limite de 10 tentativas por minuto por IP.

## Variáveis de ambiente

| Variável | Para quê |
|---|---|
| `DATA_DIR` | Onde gravar `config.json`. Padrão `/data` se existir. |
| `RAILWAY_RUN_UID` | `0` no Railway, para a imagem .NET (usuário não-root) conseguir gravar no volume. |
| `APP_SENHA` | Reserva para a senha da consulta (o painel tem prioridade). |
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

Todas as rotas de consulta exigem o cabeçalho `X-Sessao` (obtido em `POST /api/login`) quando existe senha de consulta. Rotas `/api/admin/*`: `status`, `primeiro-acesso`, `login`, `logout`, `config` (GET/PUT) e `testar`.

```json
POST /api/frete/consultar
{
  "cep": "13186000",            // ou "ibge": 3519071
  "pesoKg": 120,
  "raioKm": 30,
  "caixa": { "comprimentoCm": 40, "larguraCm": 30, "alturaCm": 30, "pesoMaxKg": 20 },
  "valorDeclarado": 1500,
  "limiteMelhorEnvioKg": 300,
  "produto": "livros",           // livros | didaticos | revistas | catalogos | guias | formularios | prospectos | outro
  "volumes": [                   // opcional: volumes como no Melhor Envio (substitui a caixa padrão)
    { "comprimentoCm": 40, "larguraCm": 30, "alturaCm": 30, "pesoKg": 9.92, "quantidade": 37 },
    { "comprimentoCm": 30, "larguraCm": 20, "alturaCm": 20, "pesoKg": 4.99, "quantidade": 1 }
  ]
}
```

A resposta traz `destino`, `tabela` (status `exata` | `proxima` | `cotar` | `acima`, opções no raio, texto do pedido de cotação), `melhorEnvio` (serviços com preço, prazo ou erro), `correios` (modalidades com preço por objeto e total) e `melhorOpcao`.

Regras do Melhor Envio: só é consultado com CEP e peso até `limiteMelhorEnvioKg`. O peso é dividido em caixas iguais (`ceil(peso / pesoMaxKg)`) e enviado como `products` com `quantity`. O preço usado é `custom_price` (com os descontos da conta), senão `price`.

## Rodar local

```bash
cp .env.example .env    # preencha; o .NET não lê .env sozinho: exporte as variáveis ou use o painel do Railway
dotnet run
```

## Deploy (Railway)

O `Dockerfile` na raiz é detectado automaticamente. Precisa de um volume montado em `/data` e da variável
`RAILWAY_RUN_UID=0`. Depois do deploy, abra `/admin.html` com o código de primeiro acesso dos logs.

## Atualizar a tabela de parceiros

```bash
pip install openpyxl
python scripts/atualizar_base.py Fretes_Metrics_....xlsx
```

Se aparecer cidade sem correspondência no IBGE, corrija a grafia na planilha ou inclua em `ALIAS` no script.
