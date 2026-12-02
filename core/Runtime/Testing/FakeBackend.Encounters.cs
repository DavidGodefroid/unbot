using System;
using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Game.Core.Spawning;

namespace Game.Core.Testing
{
    /// <content>Rencontres du serveur simulé : composition, contrôle du résumé, récompense.</content>
    public sealed partial class FakeBackend
    {
        private readonly Dictionary<string, Encounter> _open = new Dictionary<string, Encounter>(StringComparer.Ordinal);
        private readonly HashSet<string> _closed = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _expired = new HashSet<string>(StringComparer.Ordinal);
        private readonly Queue<Encounter> _scripted = new Queue<Encounter>();

        /// <summary>Fait arriver à échéance les rencontres délivrées restées sans résumé (une heure sur
        /// le serveur) : la série se termine (ADR 0005), et leur résumé sera refusé <c>EXPIRED</c>.</summary>
        public void ExpireOpenEncounter()
        {
            if (_open.Count == 0)
            {
                return;
            }

            _expired.UnionWith(_open.Keys);
            _open.Clear();
            _streak.End();
            GroupsDestroyedInStreak = 0;
        }

        /// <summary>Impose la composition de la prochaine rencontre délivrée, au lieu de la générer :
        /// robots numérotés à partir de 1, et une caisse d'arme si <paramref name="weaponCrate"/> est donné.
        /// La graine, la menace et le rang restent ceux du serveur simulé.</summary>
        public void QueueEncounter(IReadOnlyList<RobotType> robots, WeaponId? weaponCrate = null)
        {
            _ = robots ?? throw new ArgumentNullException(nameof(robots));
            var group = new List<EncounterRobot>();
            for (int i = 0; i < robots.Count; i++)
            {
                group.Add(new EncounterRobot { RobotId = (uint)(i + 1), Type = robots[i] });
            }

            var pickups = new List<EncounterPickup>();
            if (weaponCrate.HasValue)
            {
                pickups.Add(new EncounterPickup { PickupId = 1, Type = PickupType.WeaponCrate, Weapon = weaponCrate });
            }

            _scripted.Enqueue(new Encounter { Robots = group, Pickups = pickups });
        }

        /// <summary>Compose la rencontre demandée, comme le ferait le serveur.</summary>
        partial void Compose(EncounterRequest request, ref BackendResult<Encounter> result)
        {
            if (!(request.PlayableAreaM2 > 0f) || float.IsInfinity(request.PlayableAreaM2))
            {
                result = BackendResult<Encounter>.Failure(BackendErrorCode.InvalidArgument, "playable_area_m2");
                return;
            }

            bool redeliver = RedeliversOpenEncounter && _delivered.Count > 0 && _open.ContainsKey(_delivered[_delivered.Count - 1].EncounterId);
            if (request.StreakEnded && !IgnoresStreakEnded && (!redeliver || AppliesStreakEndedOnRedelivery))
            {
                // ADR 0006 et 0007 : la série se termine dans la transaction de la demande ; une rencontre
                // nouvelle repart en vague 1, une rencontre redélivrée sera créditée dans la nouvelle série.
                StreakEndsDeclared++;
                _streak.End();
                GroupsDestroyedInStreak = 0;
            }

            if (redeliver)
            {
                // ADR 0005 : la rencontre en cours est redélivrée à l'identique.
                Redeliveries++;
                result = BackendResult<Encounter>.Success(_delivered[_delivered.Count - 1]);
                return;
            }

            var unlocked = new List<WeaponId>();
            foreach (WeaponConfig weapon in _config.Weapons.All)
            {
                if (_progression.IsUnlocked(weapon.Id))
                {
                    unlocked.Add(weapon.Id);
                }
            }

            ulong seed = (((ulong)_random.NextUInt() << 32) | _random.NextUInt()) >> 1;
            int threat = request.Cell.Length == 0 ? _config.Spawn.ThreatDefaultWithoutLocation : ThreatLevel;
            Encounter encounter = EncounterGenerator.Generate(
                _config, seed, request.PlayableAreaM2, threat, _progression.Level, GroupsDestroyedInStreak, 1, unlocked, new SeededRandom(seed));
            if (_scripted.Count > 0)
            {
                Encounter scripted = _scripted.Dequeue();
                encounter.Robots = scripted.Robots;
                encounter.Pickups = scripted.Pickups;
            }

            encounter.EncounterId = "fake-" + (_delivered.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _delivered.Add(encounter);
            _open.Add(encounter.EncounterId, encounter);
            result = BackendResult<Encounter>.Success(encounter);
        }

        /// <summary>Contrôle le résumé et, s'il est vraisemblable, crédite la rencontre.</summary>
        partial void Judge(EncounterSummary summary, ref BackendResult<EncounterReward> result)
        {
            if (_expired.Contains(summary.EncounterId))
            {
                result = BackendResult<EncounterReward>.Failure(BackendErrorCode.Expired);
            }
            else if (_closed.Contains(summary.EncounterId))
            {
                result = BackendResult<EncounterReward>.Failure(BackendErrorCode.AlreadyCompleted);
            }
            else if (!_open.TryGetValue(summary.EncounterId, out Encounter? encounter))
            {
                result = BackendResult<EncounterReward>.Failure(BackendErrorCode.NotFound);
            }
            else
            {
                _open.Remove(summary.EncounterId);
                _closed.Add(summary.EncounterId);
                bool plausible = IsPlausible(summary, encounter);
                Rejections += plausible ? 0 : 1;
                result = plausible
                    ? BackendResult<EncounterReward>.Success(Credit(summary, encounter))
                    : BackendResult<EncounterReward>.Failure(BackendErrorCode.Implausible);
            }
        }

        private static RobotType? TypeOf(Encounter encounter, uint robotId)
        {
            for (int i = 0; i < encounter.Robots.Count; i++)
            {
                if (encounter.Robots[i].RobotId == robotId)
                {
                    return encounter.Robots[i].Type;
                }
            }

            return null;
        }

        private static bool IsPlausible(EncounterSummary summary, Encounter encounter)
        {
            IReadOnlyList<EncounterKill> kills = summary.Kills;
            if (summary.DurationMs < 0 || summary.DamageTaken < 0 || summary.ShotsFired < kills.Count
                || (kills.Count > 0 && summary.DurationMs == 0))
            {
                return false;
            }

            int previousAt = 0;
            for (int i = 0; i < kills.Count; i++)
            {
                EncounterKill kill = kills[i];
                bool repeated = false;
                for (int j = 0; j < i; j++)
                {
                    repeated |= kills[j].RobotId == kill.RobotId;
                }

                if (repeated || TypeOf(encounter, kill.RobotId) == null || kill.AtMs < previousAt || kill.AtMs > summary.DurationMs)
                {
                    return false;
                }

                previousAt = kill.AtMs;
            }

            return true;
        }

        /// <summary>Recalcule les points à partir de la composition délivrée, comme le veut docs/rpc.md.</summary>
        private EncounterReward Credit(EncounterSummary summary, Encounter encounter)
        {
            int levelBefore = _progression.Level;
            int points = 0;
            for (int i = 0; i < summary.Kills.Count; i++)
            {
                int gained = _streak.RegisterKill(TypeOf(encounter, summary.Kills[i].RobotId)!.Value);
                _progression.AddPoints(gained);
                points += gained;
            }

            TotalKills += summary.Kills.Count;
            long streakScore = _streak.Score;
            if (summary.Died)
            {
                _streak.End();
                GroupsDestroyedInStreak = 0;
            }
            else
            {
                GroupsDestroyedInStreak++;
            }

            var unlocked = new List<WeaponId>();
            foreach (WeaponConfig weapon in _config.Weapons.All)
            {
                if (weapon.UnlockLevel > levelBefore && weapon.UnlockLevel <= _progression.Level)
                {
                    unlocked.Add(weapon.Id);
                }
            }

            return new EncounterReward
            {
                Points = points,
                XpTotal = _progression.TotalXp,
                Level = _progression.Level,
                StreakScore = streakScore,
                Multiplier = _streak.Multiplier,
                Unlocked = unlocked,
            };
        }
    }
}
