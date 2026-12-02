using System;
using Game.Core.Contracts;
using Game.Net.Json;

namespace Game.Net
{
    /// <content>Entrées des RPC. Chacune porte <c>api_version</c> : le serveur répond
    /// <c>VERSION_MISMATCH</c> si le majeur diffère (docs/rpc.md).</content>
    public static partial class RpcCodec
    {
        public static string EncodeGetProfile()
        {
            return End(Begin());
        }

        public static string EncodeEnterCell(string cell)
        {
            return End(Begin().Field("cell", cell ?? string.Empty));
        }

        /// <summary><c>cell</c> est omise quand la localisation est refusée : menace fixe côté serveur.
        /// <c>streak_ended</c> n'est écrit que s'il est vrai (ADR 0006) : faux, l'entrée reste celle
        /// qu'attend un serveur plus ancien.</summary>
        public static string Encode(EncounterRequest request)
        {
            JsonWriter writer = Cell(Begin(), request.Cell)
                .Field("playable_area_m2", request.PlayableAreaM2)
                .Field("device_tier", Name(request.DeviceTier));
            return End(request.StreakEnded ? writer.Field("streak_ended", true) : writer);
        }

        public static EncounterRequest DecodeEncounterRequest(JsonValue doc)
        {
            return new EncounterRequest
            {
                Cell = OptionalString(doc, "cell"),
                PlayableAreaM2 = (float)doc.Get("playable_area_m2").AsDouble(),
                DeviceTier = (DeviceTier)IndexOf(Tiers, doc.Get("device_tier"), nameof(DeviceTier)),
                StreakEnded = doc.TryGet("streak_ended", out JsonValue streakEnded) && streakEnded.AsBool(),
            };
        }

        /// <summary>Le client n'envoie aucun point : le score est recalculé par le serveur.</summary>
        public static string Encode(EncounterSummary summary)
        {
            return End(Begin()
                .Field("encounter_id", summary.EncounterId)
                .Field("duration_ms", summary.DurationMs)
                .Field("shots_fired", summary.ShotsFired)
                .Items("kills", summary.Kills, (writer, kill) => writer.BeginObject()
                    .Field("robot_id", kill.RobotId)
                    .Field("weapon", Name(kill.Weapon))
                    .Field("weak_point", kill.WeakPoint)
                    .Field("at_ms", kill.AtMs)
                    .EndObject())
                .Field("damage_taken", summary.DamageTaken)
                .Field("died", summary.Died));
        }

        public static EncounterSummary DecodeSummary(JsonValue doc)
        {
            return new EncounterSummary
            {
                EncounterId = doc.Get("encounter_id").AsString(),
                DurationMs = doc.Get("duration_ms").AsInt(),
                ShotsFired = doc.Get("shots_fired").AsInt(),
                Kills = ReadList(doc.Get("kills"), kill => new EncounterKill
                {
                    RobotId = UInt(kill.Get("robot_id")),
                    Weapon = Weapon(kill.Get("weapon")),
                    WeakPoint = kill.Get("weak_point").AsBool(),
                    AtMs = kill.Get("at_ms").AsInt(),
                }),
                DamageTaken = doc.Get("damage_taken").AsInt(),
                Died = doc.Get("died").AsBool(),
            };
        }

        public static string EncodeCreateSquad(string cell)
        {
            return End(Cell(Begin(), cell));
        }

        public static string EncodeJoinSquad(string joinToken)
        {
            return End(Begin().Field("join_token", joinToken ?? string.Empty));
        }

        /// <summary><c>cursor</c> vide demande la première page.</summary>
        public static string EncodeGetLeaderboard(LeaderboardKind kind, string cursor)
        {
            return End(Begin().Field("kind", Name(kind)).Field("cursor", cursor ?? string.Empty));
        }

        private static JsonWriter Cell(JsonWriter writer, string cell)
        {
            return string.IsNullOrEmpty(cell) ? writer : writer.Field("cell", cell);
        }
    }
}
