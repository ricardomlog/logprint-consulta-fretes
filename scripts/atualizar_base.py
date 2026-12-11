"""
Atualiza Data/fretes.json a partir da planilha comparativa (mesmo formato da
Fretes_Metrics_4_Planilhas...xlsx, aba Comparativo_4_Planilhas).

Uso:  pip install openpyxl
      python scripts/atualizar_base.py caminho/da/planilha.xlsx
"""
import json, sys, unicodedata, datetime, pathlib
import openpyxl

RAIZ = pathlib.Path(__file__).resolve().parent.parent
def norm(s): return ''.join(c for c in unicodedata.normalize('NFD', str(s).strip().lower()) if unicodedata.category(c) != 'Mn').replace("'", " ").replace("-", " ")

# Grafias da planilha que diferem do nome oficial do IBGE (acrescente aqui quando aparecer outra)
ALIAS = {('embu', 'SP'): ('embu das artes', 'SP'), ('itapecirica da serra', 'SP'): ('itapecerica da serra', 'SP'),
         ('contagem', 'SP'): ('contagem', 'MG'), ('santa barbara do oeste', 'SP'): ('santa barbara d oeste', 'SP')}

mun = json.load(open(RAIZ / 'Data' / 'municipios.json', encoding='utf-8'))
idx = {(norm(m['nome']), m['uf']): m for m in mun}
wb = openpyxl.load_workbook(sys.argv[1], data_only=True)
dist = {}
for r in wb['Base_Normalizada'].iter_rows(min_row=2, values_only=True):
    if r[2] and r[6] is not None: dist[(r[2], r[4])] = r[6]
ws = wb['Comparativo_4_Planilhas']
carr = [ws.cell(1, i).value.replace(' (R$)', '') for i in range(6, 10)]
recs, faltando = [], set()
for r in ws.iter_rows(min_row=2, values_only=True):
    if not r[0]: continue
    k = (norm(r[0]), r[1]); k = ALIAS.get(k, k)
    if k not in idx: faltando.add(f'{r[0]}/{r[1]}'); continue
    recs.append({"ibge": idx[k]["ibge"], "cidadePlanilha": r[0], "capacidadeKg": r[3], "classe": r[4],
                 "precos": [round(v, 2) if isinstance(v, (int, float)) else None for v in r[5:9]],
                 "melhorPreco": round(r[10], 2), "transportadoraRecomendada": r[11], "numFornecedores": r[12],
                 "media": round(r[9], 2), "confiabilidade": r[17], "distanciaKmTabela": dist.get((r[0], r[1]))})
if faltando:
    sys.exit('Cidades sem correspondência no IBGE (corrija a grafia ou inclua em ALIAS): ' + ', '.join(sorted(faltando)))
json.dump({"atualizadoEm": datetime.date.today().isoformat(), "origem": pathlib.Path(sys.argv[1]).name,
           "transportadoras": carr, "cotacoes": recs},
          open(RAIZ / 'Data' / 'fretes.json', 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
print(f'{len(recs)} cotações gravadas em Data/fretes.json')
