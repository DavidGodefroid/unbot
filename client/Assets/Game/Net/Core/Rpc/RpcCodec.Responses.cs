using System;
using Game.Core.Contracts;
using Game.Net.Json;

namespace Game.Net
{
    /// <content>Sorties des RPC. Les lecteurs ne regardent pas <c>api_version</c> : c'est
    /// <c>RpcBackend</c> qui la contrôle avant de lire le reste.</content>
    public static partial class RpcCodec
    {
        public static PlayerProfile DecodeProfile(JsonValue doc)
        {
            return new PlayerProfile
            {
                UserId = doc.Get("user_id").AsString(),
                DisplayName = doc.Get("display_name").AsString(),
                Level = doc.Get("level").AsInt(),
                Xp = doc.Get("xp").AsLong(),
                XpNextLevel = doc.TryGet("xp_next_level", out JsonValue next) ? next.AsLong() : (long?)null,
                UnlockedWeapons = ReadList(doc.Get("unlocked_weapons"), Weapon),
                BestStreak = doc.Get("best_streak").AsLong(),
                TotalKills = doc.Get("total_kills").AsLong(),
                ExcludedFromLeaderboards = doc.Get("excluded_from_leaderboards").AsBool(),
            };
        }

        public static string Encode(PlayerProfile profile)
        {
            JsonWriter writer = Begin()
                .Field("user_id", profile.UserId)
                .Field("display_name", profile.DisplayName)
                .Field("level", profile.Level)
                .Field("xp", profile.Xp);
            if (profile.XpNextLevel.HasValue)
            {
                writer.Field("xp_next_level", profile.XpNextLevel.Value);
            }

            return End(writer
                .Items("unlocked_weapons", profile.UnlockedWeapons, (w, weapon) => w.Value(Name(weapon)))
                .Field("best_streak", profile.BestStreak)
                .Field("total_kills", profile.TotalKills)
                .Field("excluded_from_leaderboards", profile.ExcludedFromLeaderboards));
        }

        public static CellInfo DecodeCell(JsonValue doc)
        {
            return new CellInfo
            {
                Cell = doc.Get("cell").AsString(),
                ThreatLevel = doc.Get("threat_level").AsInt(),
                PeriodEndsAt = ParseDate(doc.Get("period_ends_at").AsString()),
            };
        }

        public static string Encode(CellInfo cell)
        {
            return End(Begin().Field("cell", cell.Cell).Field("threat_level", cell.ThreatLevel).Field("period_ends_at", cell.PeriodEndsAt));
        }

        /// <summary><c>seed</c> est lue comme un entier de 64 bits exact, jamais par un <c>double</c>,
        /// et doit tenir sur 63 bits (docs/rpc.md).</summary>
        public static Encounter DecodeEncounter(JsonValue doc)
        {
            long seed = doc.Get("seed").AsLong();
            if (seed < 0)
            {
                throw new JsonFormatException("seed négative : " + seed);
            }

            return new Encounter
            {
                EncounterId = doc.Get("encounter_id").AsString(),
                Seed = (ulong)seed,
                ThreatLevel = doc.Get("threat_level").AsInt(),
                Wave = doc.Get("wave").AsInt(),
                Robots = ReadList(doc.Get("robots"), robot => new EncounterRobot
                {
                    RobotId = UInt(robot.Get("robot_id")),
                    Type = (RobotType)IndexOf(Robots, robot.Get("type"), nameof(RobotType)),
                }),
                Pickups = ReadList(doc.Get("pickups"), pickup => new EncounterPickup
                {
                    PickupId = UInt(pickup.Get("pickup_id")),
                    Type = (PickupType)IndexOf(Pickups, pickup.Get("type"), nameof(PickupType)),
                    Weapon = pickup.TryGet("weapon", out JsonValue weapon) ? Weapon(weapon) : (WeaponId?)null,
                }),
                ExpiresAt = ParseDate(doc.Get("expires_at").AsString()),
            };
        }

        public static string Encode(Encounter encounter)
        {
            if (encounter.Seed > long.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(encounter), "La graine doit tenir sur 63 bits.");
            }

            return End(Begin()
                .Field("encounter_id", encounter.EncounterId)
                .Field("seed", (long)encounter.Seed)
                .Field("threat_level", encounter.ThreatLevel)
                .Field("wave", encounter.Wave)
                .Items("robots", encounter.Robots, (w, robot) => w.BeginObject()
                    .Field("robot_id", robot.RobotId)
                    .Field("type", Name(robot.Type))
                    .EndObject())
                .Items("pickups", encounter.Pickups, (w, pickup) =>
                {
                    w.BeginObject().Field("pickup_id", pickup.PickupId).Field("type", Name(pickup.Type));
                    if (pickup.Weapon.HasValue)
                    {
                        w.Field("weapon", Name(pickup.Weapon.Value));
                    }

                    w.EndObject();
                })
                .Field("expires_at", encounter.ExpiresAt));
        }

        public static EncounterReward DecodeReward(JsonValue doc)
        {
            return new EncounterReward
            {
                Points = doc.Get("points").AsInt(),
                XpTotal = doc.Get("xp_total").AsLong(),
                Level = doc.Get("level").AsInt(),
                StreakScore = doc.Get("streak_score").AsLong(),
                Multiplier = (float)doc.Get("multiplier").AsDouble(),
                Unlocked = ReadList(doc.Get("unlocked"), Weapon),
            };
        }

        public static string Encode(EncounterReward reward)
        {
            return End(Begin()
                .Field("points", reward.Points)
                .Field("xp_total", reward.XpTotal)
                .Field("level", reward.Level)
                .Field("streak_score", reward.StreakScore)
                .Field("multiplier", reward.Multiplier)
                .Items("unlocked", reward.Unlocked, (w, weapon) => w.Value(Name(weapon))));
        }

        /// <summary>Sortie de <c>rpc_create_squad</c> (avec jeton) et de <c>rpc_join_squad</c> (sans).</summary>
        public static SquadTicket DecodeSquadTicket(JsonValue doc)
        {
            return new SquadTicket
            {
                MatchId = doc.Get("match_id").AsString(),
                JoinToken = OptionalString(doc, "join_token"),
                JoinTokenExpiresAt = doc.TryGet("join_token_expires_at", out JsonValue expires) ? ParseDate(expires.AsString()) : default,
            };
        }

        public static string Encode(SquadTicket ticket)
        {
            JsonWriter writer = Begin().Field("match_id", ticket.MatchId);
            if (!string.IsNullOrEmpty(ticket.JoinToken))
            {
                writer.Field("join_token", ticket.JoinToken).Field("join_token_expires_at", ticket.JoinTokenExpiresAt);
            }

            return End(writer);
        }

        /// <summary><c>own</c> est absent si le joueur n'est pas classé ; <c>next_cursor</c> est vide à la dernière page.</summary>
        public static LeaderboardPage DecodeLeaderboard(JsonValue doc)
        {
            return new LeaderboardPage
            {
                Kind = (LeaderboardKind)IndexOf(Boards, doc.Get("kind"), nameof(LeaderboardKind)),
                Entries = ReadList(doc.Get("entries"), Entry),
                Own = doc.TryGet("own", out JsonValue own) ? Entry(own) : null,
                NextCursor = OptionalString(doc, "next_cursor"),
            };
        }

        public static string Encode(LeaderboardPage page)
        {
            JsonWriter writer = Begin().Field("kind", Name(page.Kind)).Items("entries", page.Entries, Entry);
            if (page.Own != null)
            {
                Entry(writer.Name("own"), page.Own);
            }

            return End(writer.Field("next_cursor", page.NextCursor ?? string.Empty));
        }

        private static LeaderboardEntry Entry(JsonValue doc)
        {
            return new LeaderboardEntry
            {
                Rank = doc.Get("rank").AsLong(),
                UserId = doc.Get("user_id").AsString(),
                DisplayName = doc.Get("display_name").AsString(),
                Score = doc.Get("score").AsLong(),
            };
        }

        private static void Entry(JsonWriter writer, LeaderboardEntry entry)
        {
            writer.BeginObject()
                .Field("rank", entry.Rank)
                .Field("user_id", entry.UserId)
                .Field("display_name", entry.DisplayName)
                .Field("score", entry.Score)
                .EndObject();
        }
    }
}
