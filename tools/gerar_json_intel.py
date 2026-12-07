"""Regenera data/cpus_intel.json a partir de data/cpus_intel.csv.
Uso: python tools/gerar_json_intel.py
"""
import csv
import json
import re
from pathlib import Path


def chave(nome: str) -> str:
    n = str(nome).lower().replace("™", "").replace("®", "").replace("\u200b", "")
    n = re.sub(r"\((r|tm)\)", "", n)
    n = re.sub(r"^\s*\d+(st|nd|rd|th) gen\s+", "", n)
    n = re.sub(r"@.*|\bw/ .*|\bwith .*", "", n)
    n = re.sub(r"\b(\d+|dual|triple|quad|six|eight|twelve|sixteen)-core\b|\bprocessor\b|\bcpu\b|\(oem only\)", "", n)
    return re.sub(r"\s+", " ", n).strip()


data = Path(__file__).resolve().parent.parent / "data"
saida = {}
with (data / "cpus_intel.csv").open(encoding="utf-8-sig", newline="") as arquivo:
    for linha in csv.DictReader(arquivo, delimiter=";"):
        nome = linha["nome"]
        saida[chave(nome)] = {
            "nome": nome,
            "familia": linha["familia"],
            "tdp": float(linha["tdp_w"]),
        }
(data / "cpus_intel.json").write_text(
    json.dumps(saida, ensure_ascii=False, indent=1) + "\n", encoding="utf-8"
)
print(f"{len(saida)} CPUs gravadas em cpus_intel.json")
