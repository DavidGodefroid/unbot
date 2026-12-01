#!/usr/bin/env bash
# Test de tools/check.sh : construit un faux dépôt dans un dossier temporaire et observe,
# zone par zone, un succès puis chaque échec attendu. Demande les mêmes outils que check.sh
# et un accès à nuget.org. Usage : tools/tests/check_test.sh   (quelques minutes)

set -uo pipefail

CHECK="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/check.sh"
F="$(mktemp -d)"
trap 'rm -rf "$F" "$F.toml" "$F.up"' EXIT
export UNBOT_ROOT="$F" GIT_CONFIG_GLOBAL=/dev/null
export GIT_AUTHOR_NAME=t GIT_AUTHOR_EMAIL=t@example.invalid
export GIT_COMMITTER_NAME=t GIT_COMMITTER_EMAIL=t@example.invalid
unset UNBOT_INTEGRATION UNBOT_BASE_REF
cd /
failures=0

# expect <code attendu, ou « ko » pour tout code non nul> <motif attendu en sortie> <args...>
expect() {
  local want="$1" pattern="$2" out rc=0
  shift 2
  out="$(bash "$CHECK" "$@" 2>&1)" || rc=$?
  if { [ "$want" = "$rc" ] || { [ "$want" = ko ] && [ "$rc" -ne 0 ]; }; } &&
    grep -qE -- "$pattern" <<<"$out"; then
    printf 'ok    %-32s code %-3s %s\n' "$CASE" "$rc" "$(grep -m 1 -E -- "$pattern" <<<"$out")"
  else
    printf 'RATÉ  %-32s code %s, attendu %s avec /%s/\n%s\n' "$CASE" "$rc" "$want" "$pattern" "$out"
    failures=$((failures + 1))
  fi
}
commit() { git -C "$F" add -A && git -C "$F" commit -qm "$1"; }
set_base() { git -C "$F" update-ref refs/remotes/origin/main HEAD; }

git init -q -b main "$F"
echo fixture >"$F/README.md"
commit init
set_base

CASE="sans argument" expect 64 '^Usage'
CASE="zone inconnue" expect 64 '^Usage' nimporte
CASE="dossier absent" expect 66 "n'existe pas" core
# Aucun code de sortie ne vient de l'environnement.
CASE="FAIL_CODE=0 ignoré" FAIL_CODE=0 expect 66 "n'existe pas" core
# server/ avec des migrations seules, sans go.mod, compte comme zone absente.
mkdir -p "$F/server/migrations"
echo 'SELECT 1;' >"$F/server/migrations/0001_init.sql"
CASE="server sans go.mod" expect 66 'zone server absente : .*go.mod' server
CASE="all, zones absentes" expect 0 'absentes .*: core server proto balance client' all

# --- core -------------------------------------------------------------------------------
mkdir -p "$F/core/Tests~"
cat >"$F/core/Game.Core.csproj" <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.1</TargetFramework>
    <Nullable>enable</Nullable>
    <LangVersion>9.0</LangVersion>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup><Compile Remove="Tests~/**" /></ItemGroup>
</Project>
XML
# Versions figées dans docs/versions.md.
COVERLET='<PackageReference Include="coverlet.msbuild" Version="10.1.1" />'
tests_csproj() {
  cat >"$F/core/Tests~/Game.Core.Tests.csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Exclude>[Game.Core.Tests]*</Exclude>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.12.0" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
    $1
    <ProjectReference Include="../Game.Core.csproj" />
  </ItemGroup>
</Project>
XML
}
core_source() {
  printf 'namespace Game.Core\n{\n    public static class Calc\n    {\n        public static int Add(int a, int b) => a + b;\n%s    }\n}\n' "$1" >"$F/core/Calc.cs"
}
tests_csproj "$COVERLET"
core_source ''
printf 'using Xunit;\n\nnamespace Game.Core.Tests\n{\n    public class CalcTests\n    {\n        [Fact]\n        public void Adds() => Assert.Equal(3, Calc.Add(1, 2));\n    }\n}\n' >"$F/core/Tests~/CalcTests.cs"
(cd "$F/core" && dotnet new sln --format sln -n Game.Core >/dev/null &&
  dotnet sln add Game.Core.csproj Tests~/Game.Core.Tests.csproj >/dev/null)

CASE="core valide" expect 0 '^OK : core' core
core_source $'        public static int Sub(int a, int b)\n        {\n            if (a > b)\n            {\n                return a - b;\n            }\n\n            return b - a;\n        }\n'
CASE="core couverture < 80 %" expect ko 'below the specified 80' core
# MSBuild lit l'environnement comme des propriétés : check.sh doit l'assainir.
CASE="core ExcludeByFile ignoré" ExcludeByFile='**/Calc.cs' expect ko 'below the specified 80' core
core_source $'        public static int Zero()\n        {\n            int unused = 0;\n            return 0;\n        }\n'
CASE="core avertissement" expect ko 'CS0219' core
CASE="core NoWarn ignoré" NoWarn=CS0219 expect ko 'CS0219' core
core_source ''
printf 'namespace Game.Core {\npublic static class Bad {    }\n}\n' >"$F/core/Bad.cs"
CASE="core mal formaté" expect ko 'WHITESPACE' core
rm "$F/core/Bad.cs"
tests_csproj ''
CASE="core sans coverlet.msbuild" expect ko 'aucun rapport de couverture' core
tests_csproj "$COVERLET"

# --- server -----------------------------------------------------------------------------
mkdir -p "$F/server"
# Version de Go de docs/versions.md : téléchargée par GOTOOLCHAIN, exige golangci-lint >= 2.15.0.
# Pas de ligne « toolchain go1.27.3 » : égale à la ligne go, Go la refuse (« go mod tidy »).
printf 'module example.invalid/server\n\ngo 1.27.3\n' >"$F/server/go.mod"
server_source() {
  printf 'package server\n\n// Add additionne.\nfunc Add(a, b int) int { return a + b }\n%s' "$1" >"$F/server/add.go"
}
server_source ''
printf 'package server\n\nimport "testing"\n\nfunc TestAdd(t *testing.T) {\n\tif Add(1, 2) != 3 {\n\t\tt.Fatal("add")\n\t}\n}\n' >"$F/server/add_test.go"
printf '//go:build integration\n\npackage server\n\nimport "testing"\n\nfunc TestIntegration(t *testing.T) {\n\tt.Fatal("integration lancée")\n}\n' >"$F/server/integration_test.go"

CASE="server valide" expect 0 "SAUTÉ : tests d'intégration" server
CASE="server UNBOT_INTEGRATION=1" UNBOT_INTEGRATION=1 expect ko 'integration lancée' server
server_source $'\n// Sub soustrait.\nfunc Sub(a, b int) int {\n\tif a > b {\n\t\treturn a - b\n\t}\n\treturn b - a\n}\n'
CASE="server couverture < 70 %" expect ko 'sous le seuil de 70' server
server_source $'\nfunc  Bad( ) int {return 1}\n'
CASE="server mal formaté" expect ko 'fichiers à passer à gofmt' server
server_source $'\n// Self compare.\nfunc Self(a int) bool { return a == a }\n'
CASE="server go vet ou lint" expect ko 'a == a|identical' server
server_source ''

# --- proto ------------------------------------------------------------------------------
mkdir -p "$F/proto"
printf 'version: v2\nlint:\n  use:\n    - STANDARD\n  except:\n    - PACKAGE_DIRECTORY_MATCH\nbreaking:\n  use:\n    - FILE\n' >"$F/proto/buf.yaml"
proto_source() {
  printf 'syntax = "proto3";\n\npackage unbot.match.v1;\n\nmessage Shot {\n  %s\n}\n' "$1" >"$F/proto/match.proto"
}
proto_source 'uint32 weapon_id = 1;'
CASE="proto valide, base sans proto/" expect 0 'pas de référence, breaking sauté' proto
CASE="proto base introuvable" UNBOT_BASE_REF=origin/absente expect ko 'introuvable' proto
commit proto
set_base
CASE="proto valide, sans rupture" expect 0 '^OK : proto' proto
proto_source 'string weapon_id = 1;'
CASE="proto rupture" expect ko 'changed type' proto
proto_source 'uint32 weaponId = 1;'
CASE="proto buf lint" expect ko 'lower_snake_case' proto
proto_source 'uint32 weapon_id = 1;'
CASE="outil manquant (buf)" PATH=/usr/bin:/bin expect 127 'tools/cloud-setup.sh' proto

# --- balance ----------------------------------------------------------------------------
mkdir -p "$F/balance/schema"
# shellcheck disable=SC2016
schema() {
  printf '{"$schema": "%s", "type": "object", "required": ["hp"], "properties": {"hp": {"type": "integer", "minimum": 1}}}\n' "$1" >"$F/balance/schema/robots.schema.json"
}
schema https://json-schema.org/draft/2020-12/schema
echo '{"hp": 40}' >"$F/balance/robots.json"
CASE="balance valide" expect 0 'ok  robots.json' balance
echo '{"hp": 0}' >"$F/balance/robots.json"
CASE="balance invalide" expect ko 'robots.json : hp : 0 is less than' balance
echo '{"hp": 40' >"$F/balance/robots.json"
CASE="balance JSON illisible" expect ko 'JSON illisible' balance
echo '{"hp": 40}' >"$F/balance/robots.json"
echo '{}' >"$F/balance/weapons.json"
CASE="balance fichier sans schéma" expect ko 'weapons.json : pas de schéma' balance
mv "$F/balance/weapons.json" "$F/balance/schema/items.schema.json"
CASE="balance schéma sans fichier" expect ko 'items.schema.json : pas de fichier' balance
rm "$F/balance/schema/items.schema.json"
schema http://json-schema.org/draft-07/schema#
CASE="balance mauvais draft" expect ko 'doit valoir https://json-schema.org/draft/2020-12' balance
schema https://json-schema.org/draft/2020-12/schema
echo '{"hp": 0, "hp": 40}' >"$F/balance/robots.json"
CASE="balance clé dupliquée" expect ko 'clé dupliquée : hp' balance
echo '{"hp": 40}' >"$F/balance/robots.json"
mkdir "$F/balance/ancien"
echo '{}' >"$F/balance/ancien/robots.json"
CASE="balance JSON en sous-dossier" expect ko 'ancien/robots.json : fichier JSON dans un sous-dossier' balance
rm -r "$F/balance/ancien"
echo '{}' >"$F/balance/extra.JSON"
CASE="balance extension .JSON" expect ko 'extra.JSON : .*minuscules' balance
rm "$F/balance/extra.JSON"

# --- client -----------------------------------------------------------------------------
mkdir -p "$F/client/Assets/Game/AR/Editor"
echo 'using UnityEditor;' >"$F/client/Assets/Game/AR/Editor/Menu.cs"
mkdir -p "$F/client/Assets/Game/AR/Tests/EditMode"
echo 'using UnityEditor;' >"$F/client/Assets/Game/AR/Tests/EditMode/GridTests.cs"
printf '#if UNITY_EDITOR\nusing UnityEditor;\n#endif\n' >"$F/client/Assets/Game/AR/Guarded.cs"
CASE="client valide" expect 0 'NON VÉRIFIÉ ICI' client
echo 'using UnityEditor;' >"$F/client/Assets/Game/AR/Grid.cs"
CASE="client UnityEditor hors Editor/" expect ko 'AR/Grid.cs' client
# Un dossier Editor/ au-dessus de la racine ne blanchit rien.
mkdir -p "$F.up/Editor"
ln -s "$F" "$F.up/Editor/repo"
CASE="client racine sous Editor/" UNBOT_ROOT="$F.up/Editor/repo" expect ko 'AR/Grid.cs' client
rm "$F/client/Assets/Game/AR/Grid.cs"
# Le mot UNITY_EDITOR dans un commentaire ne vaut pas une directive #if.
printf '// UNITY_EDITOR\nusing UnityEditor;\n' >"$F/client/Assets/Game/AR/Comment.cs"
CASE="client UNITY_EDITOR en commentaire" expect ko 'AR/Comment.cs' client
rm "$F/client/Assets/Game/AR/Comment.cs"

# --- repo et all ------------------------------------------------------------------------
printf 'bin/\nobj/\n.env\n' >"$F/.gitignore"
commit tout
CASE="repo valide, sans asset" expect 0 '0 asset' repo
CASE="all valide" expect 0 'réussies : core server proto balance client repo' all
# Faux jeton assemblé à l'exécution pour ne pas déclencher gitleaks sur ce fichier.
echo "token = \"ghp_$(printf '%s' aB3dE5gH7jK9mN1pQ3sT5vW7yZ9bD1fH3jL5)\"" >"$F/.env"
CASE="repo secret, fichier ignoré" expect 0 '^OK : repo' repo
mv "$F/.env" "$F/notes.txt"
CASE="repo secret dans l'arbre" expect ko 'leaks found: 1' repo
# Une configuration gitleaks sans règle, passée par l'environnement, ne doit rien changer.
echo 'title = "vide"' >"$F.toml"
CASE="repo GITLEAKS_CONFIG ignoré" GITLEAKS_CONFIG="$F.toml" expect ko 'leaks found: 1' repo
CASE="all en échec, FAIL_CODE=0 ignoré" FAIL_CODE=0 expect 1 'en échec : repo' all
commit fuite
rm "$F/notes.txt"
commit retrait
CASE="repo secret dans l'historique" expect ko 'leaks found: 1' repo
git -C "$F" reset -q --hard HEAD~2
printf 'x' >"$F/client/Assets/Game/AR/Robot.PNG"
CASE="repo asset sans licence" expect ko 'sans licence consignée : client/Assets/Game/AR/Robot.PNG' repo
mkdir -p "$F/docs"
echo '| client/Assets/Game/AR/Robot.PNG | CC0 | auteur |' >"$F/docs/assets-licenses.md"
CASE="repo asset avec licence" expect 0 '1 asset\(s\), tous couverts' repo
# Citer un fichier ne couvre pas ses voisins ; citer un dossier (« / » final) couvre son contenu.
printf 'x' >"$F/client/Assets/Game/AR/Other.png"
CASE="repo voisin d'un fichier cité" expect ko 'sans licence consignée : client/Assets/Game/AR/Other.png' repo
rm "$F/client/Assets/Game/AR/Other.png"
mkdir -p "$F/client/Assets/Game/Presentation/Pack/Sons"
printf 'x' >"$F/client/Assets/Game/Presentation/Pack/Sons/tir.wav"
CASE="repo dossier non cité" expect ko 'sans licence consignée : client/Assets/Game/Presentation/Pack/Sons/tir.wav' repo
echo "| \`client/Assets/Game/Presentation/Pack/\` | CC0 | auteur |" >>"$F/docs/assets-licenses.md"
CASE="repo dossier cité" expect 0 '2 asset\(s\), tous couverts' repo

printf '\n%s cas en échec\n' "$failures"
exit "$((failures > 0))"
