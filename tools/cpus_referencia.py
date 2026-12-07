"""Busca de TDP por modelo de CPU (tabela interna). Uso: buscar_tdp("AMD Ryzen 5 3500 6-Core Processor")"""
import json, re
from pathlib import Path

def chave(nome):
    n = str(nome).lower().replace("™", "").replace("®", "").replace("\u200b", "")
    n = re.sub(r"\((r|tm)\)", "", n)
    n = re.sub(r"@.*|\bw/ .*|\bwith .*", "", n)
    n = re.sub(r"\b(\d+|dual|triple|quad|six|eight|twelve|sixteen)-core\b|\bprocessor\b|\(oem only\)|\bamd\b", "", n)
    return re.sub(r"\s+", " ", n).strip()

_TAB = None
def tabela():
    global _TAB
    if _TAB is None:
        _TAB = {}
        for arq in Path(__file__).parent.glob("cpus_*.json"):
            _TAB.update(json.loads(arq.read_text(encoding="utf-8")))
    return _TAB

def buscar_tdp(nome_windows):
    """Retorna o dict {'nome','tdp',...} ou None se a CPU não estiver na tabela."""
    t, k = tabela(), chave(nome_windows)
    return t.get(k) or t.get(k.replace(" pro ", " "))
