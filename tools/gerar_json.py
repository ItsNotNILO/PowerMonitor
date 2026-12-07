"""Regenera data/cpus_amd.json a partir de data/cpus_amd.csv (mesma normalização do programa).
Uso: python tools/gerar_json.py"""
import csv, json, re
from pathlib import Path

def chave(nome):
    n = str(nome).lower().replace("™", "").replace("®", "").replace("\u200b", "")
    n = re.sub(r"\((r|tm)\)", "", n)
    # igual ao CpuTdpTable.Normalize: o Windows nao reporta o prefixo de geracao
    # ("6th Gen"/"7th Gen") no nome da CPU, entao ele nao pode fazer parte da chave
    n = re.sub(r"^\s*\d+(st|nd|rd|th) gen\s+", "", n)
    n = re.sub(r"@.*|\bw/ .*|\bwith .*", "", n)
    n = re.sub(r"\b(\d+|dual|triple|quad|six|eight|twelve|sixteen)-core\b|\bprocessor\b|\(oem only\)|\bamd\b", "", n)
    return re.sub(r"\s+", " ", n).strip()

data = Path(__file__).resolve().parent.parent / "data"
saida = {}
for r in csv.DictReader(open(data / "cpus_amd.csv", encoding="utf-8-sig")):
    saida[chave(r["nome"])] = {"nome": r["nome"], "familia": r["familia"], "tdp": float(r["tdp_w"])}
(data / "cpus_amd.json").write_text(json.dumps(saida, ensure_ascii=False, indent=1), encoding="utf-8")
print(len(saida), "CPUs gravadas em cpus_amd.json")
