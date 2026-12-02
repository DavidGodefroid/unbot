using System.Collections.Generic;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Spawning;

namespace Game.Core.Simulation
{
    /// <content>Empreinte de l'état, pour vérifier qu'une partie rejouée est identique pas à pas.</content>
    public sealed partial class GameSimulation
    {
        /// <summary>
        /// Empreinte de 64 bits de tout l'état observable : état du jeu et pause, pose lue, vie, série
        /// (prédite et confirmée), progression, armes et munitions, cycle des groupes, réconciliation avec le serveur (récompenses
        /// attendues et leur attente, rencontres non confirmées, prédiction en cours, drapeau de l'ADR
        /// 0006, rencontres reçues, dernière rencontre réglée, numéros de série et de résumé), chaque
        /// robot (position, orientation, vie, état, visée), objets présents, et tous les événements
        /// émis depuis le début. Les réels y
        /// entrent au bit près. Elle ne change pas pendant une pause en combat ou en scan, et ne
        /// dépend ni de <see cref="StepCount"/> ni du fait que la file d'événements ait été vidée.
        /// </summary>
        public ulong ComputeFingerprint()
        {
            var hash = default(StateHash);
            hash.Add((int)_phase);
            hash.Add((int)_safety.Reason);
            hash.Add(_safety.FastSeconds);
            hash.Add(_playSteps);
            hash.Add(_scanSeconds);
            hash.Add(_scanHinted);
            hash.Add(_pose.Position);
            hash.Add(_pose.Rotation);
            hash.Add(_player.Health.Health);
            hash.Add(_player.Health.StatusSecondsRemaining);
            hash.Add(InCover);
            hash.Add(_player.Streak.Score);
            hash.Add(_player.Streak.Kills);
            hash.Add(_player.Streak.RecordedScore);
            hash.Add(_player.Streak.BestScore);
            hash.Add(LastStreakScore);
            hash.Add(LastStreakRecordedScore);
            hash.Add(_confirmedBestStreak);
            hash.Add(_confirmedStreakScore);
            hash.Add(_predictedLastStreakRecorded);
            hash.Add(_bestBeforeCurrentStreak);
            hash.Add(BestStreakScoreBeforeLastStreak);
            hash.Add(_confirmedSequenceStreak);
            hash.Add(_profileCall != null);
            hash.Add(_profileWaitedSteps);
            hash.Add(_lastStreakDenied);
            hash.Add(TotalXp);
            hash.Add(_confirmedXp);
            hash.Add(UnconfirmedXp);
            hash.Add(Level);
            AddArsenal(ref hash);
            hash.Add((int)EncounterPhase);
            hash.Add(Wave);
            hash.Add(_threat);
            hash.Add(_credited);
            hash.Add(_placed);
            hash.Add(UnplacedRobotsTotal);
            hash.Add(GroupsDestroyedInStreak);
            hash.Add(_encounterSteps);
            hash.Add(_shots);
            hash.Add(_damageTaken);
            hash.Add(_kills.Count);
            hash.Add(_nextGroupSeconds);
            hash.Add(_waitedSteps);
            hash.Add(_retryIn);
            AddReconciliation(ref hash);
            hash.Add(PickupsCollected);
            AddRobots(ref hash);
            IReadOnlyList<PickupEvent> pickups = _pickups.Active;
            for (int i = 0; i < pickups.Count; i++)
            {
                hash.Add(pickups[i].PickupId);
                hash.Add((int)pickups[i].Type);
                hash.Add(pickups[i].Position);
            }

            hash.Add(_events.Emitted);
            hash.Add(_events.Hash);
            return hash.Value;
        }

        private static void AddStake(ref StateHash hash, in EncounterStake stake)
        {
            hash.Add(stake.Sequence);
            hash.Add(stake.PredictedXp);
            hash.Add(stake.Streak);
            hash.Add(stake.Points);
            hash.Add(stake.RecordedScore);
            hash.Add(stake.Kills);
            hash.Add(stake.Died);
            hash.Add(stake.CreditedSinceDeclaration);
        }

        /// <summary>Ce qui attend le serveur ou en dépend (ADR 0005 et 0006).</summary>
        private void AddReconciliation(ref StateHash hash)
        {
            hash.Add(_rewardCalls.Count);
            for (int i = 0; i < _rewardCalls.Count; i++)
            {
                hash.Add(_rewardCalls[i].WaitedSteps);
                AddStake(ref hash, _rewardCalls[i].Stake);
            }

            hash.Add(_unconfirmed.Count);
            for (int i = 0; i < _unconfirmed.Count; i++)
            {
                AddStake(ref hash, _unconfirmed[i]);
            }

            hash.Add(_pendingXp);
            hash.Add(_predictedXp);
            hash.Add(_recordedPoints);
            hash.Add(_confirmedSequence);
            hash.Add(_summarySequence);
            hash.Add(_streakGeneration);
            hash.Add(_player.Streak.Generation);
            hash.Add(_streakEndUndeclared);
            hash.Add(_requestDeclaresStreakEnd);
            hash.Add(_lowerOnlyFromStreak);
            hash.Add(_lowerOnlyThroughSequence);
            hash.Add(_requestSequence);
            hash.Add(_declaredThroughSequence);
            hash.Add(_declarationConfirmed);
            hash.Add(_declaredStreak);
            hash.Add(_creditedSinceDeclaration);
            hash.Add(_unrecordedSinceDeclaration);
            hash.Add(_lastCompletedId);
            hash.Add(_redeliveryRetries);
        }

        private void AddArsenal(ref StateHash hash)
        {
            hash.Add((int)_arsenal.Equipped);
            hash.Add(_arsenal.IsReloading);
            hash.Add(_arsenal.IsSwitching);
            hash.Add(_arsenal.IsZoomed);
            hash.Add(_arsenal.SpreadDegrees);
            IReadOnlyList<WeaponConfig> weapons = _config.Weapons.All;
            for (int i = 0; i < weapons.Count; i++)
            {
                WeaponId id = weapons[i].Id;
                hash.Add(_arsenal.IsAvailable(id));
                hash.Add(_arsenal.Magazine(id));
                hash.Add(_arsenal.Reserve(id) ?? -1);
            }
        }

        private void AddRobots(ref StateHash hash)
        {
            IReadOnlyList<Robot> robots = _robots.Robots;
            for (int i = 0; i < robots.Count; i++)
            {
                Robot robot = robots[i];
                hash.Add(robot.Id);
                hash.Add((int)robot.Type);
                hash.Add(robot.Position);
                hash.Add(robot.Yaw);
                hash.Add(robot.Health);
                hash.Add((int)robot.State);
                hash.Add(robot.StateSeconds);
                hash.Add(robot.AimProgress);
                hash.Add(robot.HasAttackToken);
            }
        }
    }
}
