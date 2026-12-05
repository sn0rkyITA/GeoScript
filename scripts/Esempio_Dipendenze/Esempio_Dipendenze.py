"""Script di esempio con una dipendenza esterna.

GeoDesktop legge gli import con l'analisi AST e installa 'requests' in anticipo,
senza requirements.txt e senza modificare questo file.
"""
import requests

print(f"requests {requests.__version__} disponibile nel runtime portable")
