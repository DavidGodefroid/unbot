#!/usr/bin/env bash
# Test de tools/check.sh : construit un faux dépôt dans un dossier temporaire et observe,
# zone par zone, un succès puis chaque échec attendu. Demande les mêmes outils que check.sh
# et un accès à nuget.org. Usage : tools/tests/check_test.sh   (quelques minutes)

set -uo pipefail

CHECK="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/check.sh"
GEN_META="$(dirname "$CHECK")/gen-meta.sh"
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
# expect_cmd <code attendu> <motif attendu en sortie> <commande...> : pour un autre script.
expect_cmd() {
  local want="$1" pattern="$2" out rc=0
  shift 2
  out="$("$@" 2>&1)" || rc=$?
  if [ "$want" = "$rc" ] && grep -qE -- "$pattern" <<<"$out"; then
    printf 'ok    %-32s code %-3s %s\n' "$CASE" "$rc" "$(grep -m 1 -E -- "$pattern" <<<"$out")"
  else
    printf 'RATÉ  %-32s code %s, attendu %s avec /%s/\n%s\n' "$CASE" "$rc" "$want" "$pattern" "$out"
    failures=$((failures + 1))
  fi
}
gen_meta() { bash "$GEN_META" >/dev/null; }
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
# Sorties dans un dossier caché, comme le vrai core/ : bin/ et obj/ exigeraient un .meta.
cat >"$F/core/Directory.Build.props" <<'XML'
<Project>
  <PropertyGroup>
    <BaseOutputPath>$(MSBuildThisFileDirectory).build/bin/$(MSBuildProjectName)/</BaseOutputPath>
    <BaseIntermediateOutputPath>$(MSBuildThisFileDirectory).build/obj/$(MSBuildProjectName)/</BaseIntermediateOutputPath>
  </PropertyGroup>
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

# --- .meta du paquet Unity core/ (tools/gen-meta.sh) --------------------------------------
CASE="core sans .meta" expect ko '\.meta manquant : core/Calc\.cs\.meta' core
CASE="gen-meta --check, manquants" expect_cmd 1 'core : 4 \.meta manquant\(s\), 0 orphelin' bash "$GEN_META" --check
mkdir "$F/core/Sub" "$F/core/.cache"
echo 'guid: garde' >"$F/core/Game.Core.sln.meta"
CASE="gen-meta crée les manquants" expect_cmd 0 'core : 4 \.meta créé' bash "$GEN_META"
# GUID = md5 du chemin relatif à la racine ; un .meta existant n'est pas réécrit ; les
# dossiers cachés et « ~ » n'en reçoivent pas.
CASE="gen-meta GUID déterministe" expect_cmd 0 "^guid: $(printf '%s' core/Calc.cs | md5sum | cut -c1-32)\$" \
  cat "$F/core/Calc.cs.meta"
CASE="gen-meta dossier" expect_cmd 0 '^folderAsset: yes$' cat "$F/core/Sub.meta"
CASE="gen-meta garde l'existant" expect_cmd 0 '^guid: garde$' cat "$F/core/Game.Core.sln.meta"
CASE="gen-meta ignore .x et x~" expect_cmd 2 'No such file' ls "$F/core/.cache.meta" "$F/core/Tests~.meta"
CASE="gen-meta idempotent" expect_cmd 0 'core : 0 \.meta créé' bash "$GEN_META"
rmdir "$F/core/Sub"
CASE="core .meta orphelin" expect ko '\.meta orphelin : core/Sub\.meta' core
rm "$F/core/Sub.meta"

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
gen_meta
CASE="core mal formaté" expect ko 'WHITESPACE' core
rm "$F/core/Bad.cs" "$F/core/Bad.cs.meta"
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
# TestReglage relit un fichier hors du module, comme le serveur relit ../balance.
cat >"$F/server/add_test.go" <<'GO'
package server

import (
	"os"
	"strings"
	"testing"
)

func TestAdd(t *testing.T) {
	if Add(1, 2) != 3 {
		t.Fatal("add")
	}
}

func TestReglage(t *testing.T) {
	data, err := os.ReadFile("../reglage.txt")
	if err != nil || strings.TrimSpace(string(data)) != "bon" {
		t.Fatal("réglage relu : mauvais")
	}
}
GO
echo bon >"$F/reglage.txt"
printf '//go:build integration\n\npackage server\n\nimport "testing"\n\nfunc TestIntegration(t *testing.T) {\n\tt.Fatal("integration lancée")\n}\n' >"$F/server/integration_test.go"

CASE="server valide" expect 0 "SAUTÉ : tests d'intégration" server
# Le cache de « go test » ne suit pas les fichiers hors du module : sans -count=1, le
# résultat précédent serait resservi.
echo mauvais >"$F/reglage.txt"
CASE="server fichier hors module relu" expect ko 'réglage relu : mauvais' server
echo bon >"$F/reglage.txt"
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
# Satori (analyse) est embarqué par le paquet Nakama : aucun fichier du projet ne le cite,
# même en commentaire ou dans une définition d'assembly.
mkdir -p "$F/client/Assets/Game/Net"
echo '// var client = new Satori.Client();' >"$F/client/Assets/Game/Net/Analytics.cs"
CASE="client référence à Satori" expect ko 'Net/Analytics.cs' client
rm "$F/client/Assets/Game/Net/Analytics.cs"
echo '{ "references": [ "SatoriRuntime" ] }' >"$F/client/Assets/Game/Net/Game.Net.asmdef"
CASE="client Satori dans un asmdef" expect ko 'Net/Game.Net.asmdef' client
rm "$F/client/Assets/Game/Net/Game.Net.asmdef"

# --- ar : cœur pur de Game.AR, testé hors Unity -------------------------------------------
AR="$F/client/Assets/Game/AR"
CASE="ar sans Occupancy/" expect 66 'zone ar absente' ar
mkdir -p "$AR/Occupancy" "$AR/Tiers"
ar_source() {
  printf 'namespace Game.AR.Occupancy\n{\n    public static class Cell\n    {\n        public static int Twice(int a) => Game.Core.Calc.Add(a, a);\n%s    }\n}\n' "$1" >"$AR/Occupancy/Cell.cs"
}
ar_test() {
  printf 'using Game.AR.Occupancy;\nusing NUnit.Framework;\n\nnamespace Game.AR.Tests\n{\n    public class CellTests\n    {\n        [Test]\n        public void Doubles() => Assert.AreEqual(%s, Cell.Twice(2));\n    }\n}\n' "$1" >"$AR/Tests/EditMode/Occupancy/CellTests.cs"
}
ar_source ''
CASE="ar sans test" expect ko 'aucun fichier de test' ar
mkdir -p "$AR/Tests/EditMode/Occupancy"
ar_test 4
CASE="ar valide" expect 0 '^OK : ar' ar
ar_test 5
CASE="ar test en échec" expect ko 'Failed Doubles|Failed!' ar
ar_test 4
ar_source $'        public static int Zero()\n        {\n            int unused = 0;\n            return 0;\n        }\n'
CASE="ar avertissement" expect ko 'CS0219' ar
ar_source ''
# Tout sous-dossier de AR/ est pur et lié avec ses tests, sans liste à tenir à jour.
mkdir -p "$AR/World" "$AR/Tests/EditMode/World"
printf 'namespace Game.AR.World\n{\n    public static class Floor\n    {\n        public static int Height() => 3;\n    }\n}\n' >"$AR/World/Floor.cs"
ar_world_test() {
  printf 'using Game.AR.World;\nusing NUnit.Framework;\n\nnamespace Game.AR.Tests\n{\n    public class FloorTests\n    {\n        [Test]\n        public void IsThree() => Assert.AreEqual(%s, Floor.Height());\n    }\n}\n' "$1" >"$AR/Tests/EditMode/World/FloorTests.cs"
}
ar_world_test 4
CASE="ar test en échec, autre dossier" expect ko 'Failed IsThree|Failed!' ar
ar_world_test 3
CASE="ar deux dossiers purs" expect 0 'Passed: +2, Skipped' ar
# Les fichiers qui dépendent de Unity restent à la racine de AR/, de Tests/EditMode/ ou dans
# Tests/PlayMode/ : ils ne sont pas liés, sinon la compilation échouerait.
mkdir -p "$AR/Tests/PlayMode"
printf 'using UnityEngine;\n\npublic class Rig : MonoBehaviour\n{\n}\n' >"$AR/Rig.cs"
printf 'using UnityEngine;\n\npublic class RigTests\n{\n    GameObject _rig;\n}\n' >"$AR/Tests/EditMode/RigTests.cs"
cp "$AR/Tests/EditMode/RigTests.cs" "$AR/Tests/PlayMode/RigPlayTests.cs"
CASE="ar fichiers Unity à la racine" expect 0 'Passed: +2, Skipped' ar
# Rangé dans un dossier pur, un fichier Unity est refusé, avec son chemin.
cp "$AR/Rig.cs" "$AR/World/Rig.cs"
CASE="ar fichier Unity en dossier pur" expect ko 'AR/World/Rig.cs' ar
rm "$AR/World/Rig.cs"
printf '// UnityEngine. Rien ici ne dépend de UnityEngine.\n' >"$AR/World/Note.cs"
CASE="ar Unity cité en commentaire" expect 0 '^OK : ar' ar
cp "$AR/Tests/EditMode/RigTests.cs" "$AR/Tests/EditMode/World/RigTests.cs"
CASE="ar test Unity en dossier pur" expect ko 'EditMode/World/RigTests.cs' ar
rm "$AR/Tests/EditMode/World/RigTests.cs"
# Un dossier pur sans dossier de tests est signalé, pas refusé.
mkdir -p "$AR/Tracking"
printf 'namespace Game.AR.Tracking\n{\n    public static class Speed\n    {\n        public static int Zero() => 0;\n    }\n}\n' >"$AR/Tracking/Speed.cs"
CASE="ar dossier pur sans test" expect 0 'NON TESTÉ : .*Tracking' ar

# --- net : cœur pur de Game.Net, testé hors Unity -----------------------------------------
NET="$F/client/Assets/Game/Net"
CASE="net sans Core/" expect 66 'zone net absente' net
mkdir -p "$NET/Core/Cells" "$NET/Tests/EditMode"
net_source() {
  printf 'namespace Game.Net\n{\n    public static class Codec\n    {\n        public static int Twice(int a) => Game.Core.Calc.Add(a, a);\n%s    }\n}\n' "$1" >"$NET/Core/Codec.cs"
}
net_test() {
  printf 'using NUnit.Framework;\n\nnamespace Game.Net.Tests\n{\n    public class CodecTests\n    {\n        [Test]\n        public void Doubles() => Assert.AreEqual(%s, Codec.Twice(2));\n    }\n}\n' "$1" >"$NET/Tests/EditMode/Core/CodecTests.cs"
}
net_source ''
CASE="net sans test" expect ko 'aucun fichier de test' net
mkdir -p "$NET/Tests/EditMode/Core"
net_test 4
CASE="net valide" expect 0 '^OK : net' net
net_test 5
CASE="net test en échec" expect ko 'Failed Doubles|Failed!' net
net_test 4
net_source $'        public static int Zero()\n        {\n            int unused = 0;\n            return 0;\n        }\n'
CASE="net avertissement" expect ko 'CS0219' net
net_source ''
# H3 : la bibliothèque n'existe que dans le projet de tests, qui définit UNBOT_H3 et compile
# lui-même H3CellIndexer.cs. Le test croisé tourne donc, et un écart le fait échouer.
h3_indexer() {
  printf '#if UNBOT_H3\nnamespace Game.Net\n{\n    public static class H3CellIndexer\n    {\n        public static string Pole() => ((ulong)H3.H3Index.FromLatLng(new H3.Model.LatLng(%s, 0d), 9)).ToString("x");\n    }\n}\n#endif\n' "$1" >"$NET/Core/Cells/H3CellIndexer.cs"
}
mkdir -p "$NET/Tests/EditMode/Cells"
printf '#if UNBOT_H3\nusing NUnit.Framework;\n\nnamespace Game.Net.Tests\n{\n    public class H3Tests\n    {\n        [Test]\n        public void NorthPole() => Assert.AreEqual("890326233abffff", H3CellIndexer.Pole());\n    }\n}\n#endif\n' >"$NET/Tests/EditMode/Cells/H3Tests.cs"
h3_indexer 'System.Math.PI / 2d'
CASE="net test croisé H3 lancé" expect 0 'Passed: +2, Skipped' net
h3_indexer '-System.Math.PI / 2d'
CASE="net écart H3" expect ko 'Failed NorthPole|Failed!' net
h3_indexer 'System.Math.PI / 2d'
# Le code qui dépend de Unity ou du SDK Nakama reste à la racine de Net/ : jamais lié.
printf 'using UnityEngine;\n\npublic class Transport : MonoBehaviour\n{\n}\n' >"$NET/Transport.cs"
cp "$NET/Transport.cs" "$NET/Tests/EditMode/TransportTests.cs"
CASE="net fichiers Unity à la racine" expect 0 'Passed: +2, Skipped' net
cp "$NET/Transport.cs" "$NET/Core/Transport.cs"
CASE="net fichier Unity en dossier pur" expect ko 'Net/Core/Transport.cs' net
rm "$NET/Core/Transport.cs"
# Editor/ (scripts de build) n'est ni lié ni compté parmi les dossiers purs.
mkdir -p "$NET/Editor"
printf 'using UnityEditor;\n\npublic static class BuildCheck\n{\n}\n' >"$NET/Editor/BuildCheck.cs"
CASE="net dossier Editor/ ignoré" expect 0 'dossiers purs \(Core\)' net

# --- presentation et app : cœur pur (Core/ seulement), testé hors Unity --------------------
# Contrairement à ar et net, seul Core/ est lié : un dossier de vues Unity au même niveau
# n'est ni lié ni examiné.
pure_core_source() { # <dossier Game/X> <espace de noms> <extra>
  printf 'namespace %s\n{\n    public static class Calc2\n    {\n        public static int Twice(int a) => Game.Core.Calc.Add(a, a);\n%s    }\n}\n' "$2" "$3" >"$1/Core/Calc2.cs"
}
pure_core_test() { # <dossier Game/X> <espace de noms> <attendu>
  printf 'using NUnit.Framework;\n\nnamespace %s.Tests\n{\n    public class Calc2Tests\n    {\n        [Test]\n        public void Doubles() => Assert.AreEqual(%s, Calc2.Twice(2));\n\n        // Les tests qui lisent balance/ retrouvent le dépôt par UNBOT_ROOT.\n        [Test]\n        public void Root_is_known() => Assert.IsTrue(System.IO.File.Exists(System.IO.Path.Combine(System.Environment.GetEnvironmentVariable("UNBOT_ROOT") ?? "/nonexistent", "README.md")));\n    }\n}\n' "$2" "$3" >"$1/Tests/EditMode/Core/Calc2Tests.cs"
}
pure_core_cases() { # <zone> <dossier Game/X> <espace de noms>
  local zone="$1" dir="$2" ns="$3"
  CASE="$zone sans Core/" expect 66 "zone $zone absente" "$zone"
  mkdir -p "$dir/Core" "$dir/Tests/EditMode"
  pure_core_source "$dir" "$ns" ''
  CASE="$zone sans test" expect ko 'aucun fichier de test' "$zone"
  mkdir -p "$dir/Tests/EditMode/Core"
  pure_core_test "$dir" "$ns" 4
  CASE="$zone valide" expect 0 "^OK : $zone" "$zone"
  pure_core_test "$dir" "$ns" 5
  CASE="$zone test en échec" expect ko 'Failed Doubles|Failed!' "$zone"
  pure_core_test "$dir" "$ns" 4
  pure_core_source "$dir" "$ns" $'        public static int Zero()\n        {\n            int unused = 0;\n            return 0;\n        }\n'
  CASE="$zone avertissement" expect ko 'CS0219' "$zone"
  pure_core_source "$dir" "$ns" ''
  # Hors Core/ : fichiers et dossiers Unity jamais liés ni examinés, même s'ils ne compilent pas.
  mkdir -p "$dir/Views" "$dir/Tests/EditMode/Views" "$dir/Tests/PlayMode" "$dir/Editor"
  printf 'using UnityEngine;\n\npublic class View : MonoBehaviour\n{\n}\n' >"$dir/View.cs"
  cp "$dir/View.cs" "$dir/Views/View.cs"
  cp "$dir/View.cs" "$dir/Tests/EditMode/ViewTests.cs"
  cp "$dir/View.cs" "$dir/Tests/EditMode/Views/ViewTests.cs"
  cp "$dir/View.cs" "$dir/Tests/PlayMode/ViewPlayTests.cs"
  printf 'using UnityEditor;\n\npublic static class Setup\n{\n}\n' >"$dir/Editor/Setup.cs"
  CASE="$zone hors Core/ ignoré" expect 0 "dossiers purs \\(Core\\)" "$zone"
  # Rangé dans Core/, un fichier Unity est refusé, avec son chemin.
  cp "$dir/View.cs" "$dir/Core/View.cs"
  CASE="$zone fichier Unity dans Core/" expect ko "$(basename "$dir")/Core/View.cs" "$zone"
  rm "$dir/Core/View.cs"
  cp "$dir/View.cs" "$dir/Tests/EditMode/Core/ViewTests.cs"
  CASE="$zone test Unity dans Core/" expect ko 'EditMode/Core/ViewTests.cs' "$zone"
  rm "$dir/Tests/EditMode/Core/ViewTests.cs"
  CASE="$zone de nouveau valide" expect 0 "^OK : $zone" "$zone"
}
pure_core_cases presentation "$F/client/Assets/Game/Presentation" Game.Presentation
pure_core_cases app "$F/client/Assets/Game/App" Game.App

# --- repo et all ------------------------------------------------------------------------
printf 'bin/\nobj/\n.env\n' >"$F/.gitignore"
commit tout
CASE="repo valide, sans asset" expect 0 '0 asset' repo
CASE="all valide" expect 0 'réussies : core server proto balance client ar net presentation app repo' all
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
