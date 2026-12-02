#!/usr/bin/env bash
# Régénère Tests/EditMode/Match/MatchVectors.g.cs : les octets de chaque message de
# proto/match.proto, produits par « buf convert » (l'implémentation Go de Protobuf,
# google.golang.org/protobuf) à partir du JSON ci-dessous. MatchCodecVectorTests vérifie que
# MatchCodec écrit exactement ces octets et relit les mêmes valeurs : c'est l'aller-retour
# Go vers C# et C# vers Go de l'annexe G. Dossier ignoré par Unity (« ~ »).
#
# Usage, depuis la racine du dépôt :
#   client/Assets/Game/Net/Tests/MatchVectors~/gen.sh > client/Assets/Game/Net/Tests/EditMode/Match/MatchVectors.g.cs
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../../../../.." && pwd)"
command -v buf >/dev/null || { echo "buf manquant (docs/versions.md)" >&2; exit 127; }

# nom|type|JSON (noms de champs proto3 JSON ; entiers de 64 bits en chaînes)
vectors=(
  'PlayerState|PlayerState|{"tick":123456,"position":{"x":1.5,"y":-0.25,"z":1000},"rotation":{"y":0.70710677,"w":0.70710677},"weapon":"ASSAULT_RIFLE","status":"DOWNED"}'
  'PlayerStateDefaults|PlayerState|{"position":{},"rotation":{}}'
  'RobotSnapshot|RobotSnapshot|{"tick":300,"robots":[{"robotId":1,"position":{"x":2,"z":-3},"yaw":-3.1415927,"state":"AIMING","targetUserId":"u-1","aimProgress":0.5},{"robotId":2,"position":{}}]}'
  'RobotSnapshotSeats|RobotSnapshot|{"tick":7,"robots":[{"robotId":1,"position":{},"targetSeat":2},{"robotId":2,"position":{}}]}'
  'RobotFireIntent|RobotFireIntent|{"robotId":7,"targetUserId":"joueur-é","muzzle":{"x":0.125,"y":1.25,"z":3.5},"shotSeq":4294967295}'
  'DamageReport|DamageReport|{"robotId":3,"shotSeq":9,"blocked":true}'
  'ShotClaim|ShotClaim|{"shotSeq":12,"weapon":"SNIPER_RIFLE","origin":{"y":1.5},"direction":{"z":1},"robotId":4,"weakPoint":true,"distance":12.75}'
  'RobotDamaged|RobotDamaged|{"robotId":5,"health":-20,"byUserId":"u-2"}'
  'KillConfirmed|KillConfirmed|{"robotId":5,"byUserId":"u-2","points":150,"assistUserIds":["u-1","u-3"]}'
  'ScoreUpdate|ScoreUpdate|{"userId":"u-2","streakScore":"9007199254740993","multiplier":1.5,"health":75}'
  'WaveState|WaveState|{"phase":"ENCOUNTER","wave":3,"seed":"9223372036854775807","spawns":[{"robotId":1,"type":"SOLDIER"},{"robotId":2,"type":"MARKSMAN"}],"pickups":[{"pickupId":1,"type":"WEAPON_CRATE","position":{"x":1,"z":1},"weapon":"SNIPER_RIFLE"}],"nextWaveInMs":30000}'
  'WaveStateThreat|WaveState|{"phase":"ENCOUNTER","wave":2,"spawns":[{"robotId":1,"type":"SOLDIER"}],"threatLevel":5}'
  'PlacementReport|PlacementReport|{"robots":[{"robotId":1,"position":{"x":1,"z":2}}],"pickups":[{"pickupId":2,"position":{}}],"playableAreaM2":34.5}'
  'PickupClaim|PickupClaim|{"pickupId":2}'
  'PickupGranted|PickupGranted|{"pickupId":2,"userId":"u-1"}'
  'DownedState|DownedState|{"userId":"u-1","remainingMs":9000,"reviverUserId":"u-3","reviveProgress":0.25}'
  'HostMigration|HostMigration|{"newHostUserId":"u-3","lastSnapshot":{"tick":42,"robots":[{"robotId":1,"position":{"x":1,"z":1},"yaw":1.5,"state":"FIRING"}]}}'
  'HostMigrationEmpty|HostMigration|{"newHostUserId":"u-3"}'
  'HostMigrationSeats|HostMigration|{"newHostUserId":"u-3","lastSnapshot":{"tick":42,"robots":[{"robotId":1,"position":{},"targetSeat":3},{"robotId":2,"position":{}}]}}'
  'ColocSample|ColocSample|{"fromUserId":"u-1","serverTimeMs":"1764590400123","qrPosition":{"x":0.5,"y":1.25,"z":-2},"qrRotation":{"w":1},"still":true}'
  'SeatedPlayerState|PlayerState|{"tick":5,"position":{"x":1},"rotation":{"w":1},"inCover":true,"seat":3}'
  'CompactRobotSnapshot|CompactRobotSnapshot|{"tick":31,"robots":[{"robotId":2,"position":{"xCm":-150,"zCm":325},"yawCdeg":-9000,"state":"AIMING","targetSeat":2,"aimProgress":255},{"robotId":3,"position":{}}],"full":true}'
  'ServerFrame|ServerFrame|{"tick":90,"players":[{"tick":4,"position":{"y":1.5},"rotation":{"w":1},"inCover":true,"seat":2}],"robots":{"tick":31,"robots":[{"robotId":1,"position":{"xCm":1}}]}}'
  'PlayerStateCompact|PlayerState|{"tick":5400,"weapon":"ASSAULT_RIFLE","inCover":true,"positionCm":{"xCm":-150,"yCm":160,"zCm":325},"yawCdeg":-9000,"pitchCdeg":1250}'
  'RobotFireIntentSeat|RobotFireIntent|{"robotId":7,"muzzle":{"y":1},"shotSeq":3,"targetSeat":2}'
  'RobotDamagedSeat|RobotDamaged|{"robotId":5,"health":30,"bySeat":4}'
  'KillConfirmedSeats|KillConfirmed|{"robotId":5,"points":150,"bySeat":1,"assistSeats":[2,4]}'
  'ScoreUpdateSeat|ScoreUpdate|{"streakScore":"310","multiplier":1.4,"health":60,"seat":3}'
  'PickupGrantedSeat|PickupGranted|{"pickupId":2,"seat":2}'
  'DownedStateSeats|DownedState|{"remainingMs":9000,"reviveProgress":0.5,"seat":2,"reviverSeat":1}'
  'HostMigrationSeat|HostMigration|{"newHostUserId":"u-3","newHostSeat":3}'
  'SquadRoster|SquadRoster|{"seats":[{"seat":1,"userId":"u-1","connected":true},{"seat":2,"userId":"u-2"}],"hostSeat":1}'
  'SquadRosterNames|SquadRoster|{"seats":[{"seat":1,"userId":"u-1","connected":true,"displayName":"Zoé_42"},{"seat":2,"userId":"u-2"}],"hostSeat":1}'
  'CompactRobotSnapshotDeltas|CompactRobotSnapshot|{"tick":93,"deltas":[{"robotId":2,"dxCm":-7,"dzCm":3,"dyawCdeg":150},{"robotId":3,"state":"ARRIVING","targetSeat":0,"aimProgress":0},{"robotId":4,"state":"FIRING","targetSeat":3,"aimProgress":255}]}'
  'ServerFrameEvents|ServerFrame|{"tick":91,"robots":{"tick":93,"deltas":[{"robotId":2,"dxCm":1}]},"fireIntents":[{"robotId":2,"muzzle":{"y":1},"shotSeq":4,"targetSeat":1}],"robotsDamaged":[{"robotId":5,"health":10,"bySeat":2}],"kills":[{"robotId":5,"points":100,"bySeat":2,"assistSeats":[1]}],"scores":[{"streakScore":"100","multiplier":1.1,"health":80,"seat":2}],"downed":[{"remainingMs":5000,"seat":3}],"playerDeltas":[{"seat":2,"dtick":3,"dxCm":4,"dyCm":-1,"dzCm":2,"dyawCdeg":-350,"dpitchCdeg":20},{"seat":3,"dtick":3,"weapon":"PISTOL","status":"DOWNED","inCover":false}]}'
  'ClientFrame|ClientFrame|{"state":{"tick":12,"positionCm":{"xCm":10},"yawCdeg":100},"robots":{"tick":12,"robots":[{"robotId":1,"position":{"xCm":5}}],"full":true}}'
  'ClientFramePoseOnly|ClientFrame|{"state":{"tick":13,"positionCm":{}}}'
  'ColocSampleSide|ColocSample|{"fromUserId":"u-1","serverTimeMs":"1764590400123","qrPosition":{"x":0.5},"qrRotation":{"w":1},"still":true,"qrSideM":0.12}'
  'MatchError|MatchError|{"code":"NOT_HOST","detail":"seul l'"'"'hôte déplace les robots"}'
)

cat <<'EOF'
// <auto-generated>
// Généré par Tests/MatchVectors~/gen.sh avec buf convert (implémentation Go). Ne pas modifier.
// </auto-generated>
namespace Game.Net.Tests.Match
{
    internal static class MatchVectors
    {
EOF
for entry in "${vectors[@]}"; do
  IFS='|' read -r name type json <<<"$entry"
  hex="$(printf '%s' "$json" | buf convert "$root/proto" --type "unbot.match.v1.$type" --from '-#format=json' --to '-#format=binpb' | od -An -tx1 -v | tr -d ' \n')"
  printf '        /// <summary>%s</summary>\n' "$(printf '%s' "$json" | sed 's/&/\&amp;/g; s/</\&lt;/g; s/>/\&gt;/g')"
  printf '        public const string %s = "%s";\n\n' "$name" "$hex"
done
cat <<'EOF'
    }
}
EOF
