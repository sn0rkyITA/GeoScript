"""Script di esempio: solo libreria standard, nessuna dipendenza da installare."""
import os
import platform
import sys

print(f"Python {platform.python_version()} ({platform.architecture()[0]})")
print(f"Cartella di lavoro: {os.getcwd()}")
print(f"Script: {os.path.basename(sys.argv[0])}")
print("Output di test con caratteri accentati: àèìòù ✓")
print("Messaggio su stderr (appare in rosso nella console)", file=sys.stderr)
