#!/usr/bin/env python3
"""Valide chaque balance/<nom>.json contre balance/schema/<nom>.schema.json.

Usage : validate_balance.py <dossier balance>
Appelé par tools/check.sh balance. JSON Schema draft 2020-12 uniquement.
Sortie : 0 si tout est valide, 1 sinon, 127 si le module jsonschema manque.
"""
import json
import sys
from pathlib import Path

DRAFT = "https://json-schema.org/draft/2020-12/schema"

try:
    from jsonschema import Draft202012Validator
except ImportError:
    print(
        "ÉCHEC : module Python jsonschema (>= 4.0) manquant. Lance tools/cloud-setup.sh,\n"
        "ou : apt-get install python3-jsonschema, ou : python3 -m pip install jsonschema",
        file=sys.stderr,
    )
    sys.exit(127)


def load(path, errors):
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as exc:
        errors.append(f"{path.name} : JSON illisible ({exc})")
        return None


def main(balance):
    schema_dir = balance / "schema"
    data = {p.name[: -len(".json")]: p for p in balance.glob("*.json")}
    schemas = {p.name[: -len(".schema.json")]: p for p in schema_dir.glob("*.schema.json")}
    errors = [f"{data[n].name} : pas de schéma schema/{n}.schema.json" for n in sorted(data.keys() - schemas.keys())]
    errors += [f"schema/{schemas[n].name} : pas de fichier {n}.json" for n in sorted(schemas.keys() - data.keys())]
    if not data and not schemas:
        errors.append("aucun fichier de réglage ni schéma trouvé")

    for name in sorted(data.keys() & schemas.keys()):
        before = len(errors)
        schema, document = load(schemas[name], errors), load(data[name], errors)
        if len(errors) > before:
            continue
        if not isinstance(schema, dict) or schema.get("$schema") != DRAFT:
            errors.append(f"schema/{schemas[name].name} : \"$schema\" doit valoir {DRAFT}")
            continue
        try:
            Draft202012Validator.check_schema(schema)
        except Exception as exc:  # SchemaError, selon la version du module
            errors.append(f"schema/{schemas[name].name} : schéma invalide ({getattr(exc, 'message', exc)})")
            continue
        for err in sorted(Draft202012Validator(schema).iter_errors(document), key=lambda e: list(e.absolute_path)):
            where = "/".join(str(part) for part in err.absolute_path) or "(racine)"
            errors.append(f"{data[name].name} : {where} : {err.message}")
        if len(errors) == before:
            print(f"    ok  {data[name].name}")

    for line in errors:
        print(f"    ERREUR  {line}", file=sys.stderr)
    return 1 if errors else 0


if __name__ == "__main__":
    if len(sys.argv) != 2 or not Path(sys.argv[1]).is_dir():
        print("Usage : validate_balance.py <dossier balance>", file=sys.stderr)
        sys.exit(64)
    sys.exit(main(Path(sys.argv[1])))
