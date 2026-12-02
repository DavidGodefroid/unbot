using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Objets (annexe A, « Objets »), armes, et réconciliation de la progression avec le
    /// serveur (section 5, « Solo »).</summary>
    public class PickupAndProgressionTests
    {
        private static SimWorld World(long totalXp = 0, FakeBackendMode mode = FakeBackendMode.Online, IBackend? backend = null)
        {
            return new SimWorld(SimWorld.OpenRoom(), mode: mode, options: new GameSimulationOptions { TotalXp = totalXp }, backend: backend);
        }

        private static SimWorld Fight(long totalXp, params RobotType[] robots)
        {
            SimWorld world = World(totalXp);
            world.Backend.QueueEncounter(robots);
            world.StartFirstGroup();
            return world;
        }

        /// <summary>Un seul Éclaireur délivré par un serveur programmé, détruit par le joueur.</summary>
        /// <param name="backendTimeoutSeconds">Délai de garde des appels ; 10 s par défaut.</param>
        private static SimWorld KillOneScout(StubBackend backend, long totalXp, double backendTimeoutSeconds = 10)
        {
            backend.OnRequest = request => Task.FromResult(
                BackendResult<Encounter>.Success(StubBackend.Encounter("stub-" + backend.Requests.Count, 7, RobotType.Scout)));
            var options = new GameSimulationOptions { TotalXp = totalXp, BackendTimeoutSeconds = backendTimeoutSeconds };
            var world = new SimWorld(SimWorld.OpenRoom(), options: options, backend: backend);
            world.StartFirstGroup();
            world.StepUntil(() => world.Count(GameEventKind.RobotArrived) == 1, 5);
            Assert.True(world.Kill(1));
            return world;
        }

        [Fact]
        public void A_medkit_appears_under_60_health_and_gives_all_health_back_when_reached()
        {
            SimWorld world = Fight(0, RobotType.Brute);
            Assert.True(world.StepUntil(() => world.Sim.Health < 60, 60));

            // Annexe A : sous 60 de vie ; section 2 : à 3–8 m en intérieur, ramassée à 1,5 m.
            GameEvent spawned = Assert.Single(world.Of(GameEventKind.PickupSpawned));
            Assert.Equal((int)PickupType.Medkit, spawned.Detail);
            Assert.False(spawned.Flag);
            Assert.InRange(Vector3.Distance(spawned.Position, new Vector3(0.1f, 0f, 0.1f)), 3f, 8f);
            Assert.Equal(spawned.Id, Assert.Single(world.Sim.Pickups).PickupId);

            int before = world.Sim.Health;
            world.Teleport(spawned.Position.X + 1.4f, spawned.Position.Z);
            world.Step();

            GameEvent healed = Assert.Single(world.Of(GameEventKind.PlayerHealed));
            Assert.Equal(100 - before, healed.Amount);
            Assert.Equal(100, healed.Detail);
            Assert.Equal(spawned.Id, Assert.Single(world.Of(GameEventKind.PickupCollected)).Id);
            Assert.Equal(1, world.Sim.PickupsCollected);
            Assert.Empty(world.Sim.Pickups);
        }

        [Fact]
        public void A_medkit_gives_back_the_fraction_of_health_set_in_the_pickups_file()
        {
            // medkit.heal_fraction vaut 1 dans balance/ ; ici 0,5 : la clé n'était lue par personne.
            BalanceConfig half = Game.Core.Tests.Player.PlayerHealthTests.ConfigWith(
                BalanceLoader.PickupsFile, "\"heal_fraction\": 1.0", "\"heal_fraction\": 0.5");
            Assert.Equal(0.5f, half.Pickups.MedkitHealFraction);
            var world = new SimWorld(SimWorld.OpenRoom(), config: half);
            world.Backend.QueueEncounter(new[] { RobotType.Brute });
            world.StartFirstGroup();
            Assert.True(world.StepUntil(() => world.Sim.Health < 50, 60));
            GameEvent spawned = Assert.Single(world.Of(GameEventKind.PickupSpawned));

            int before = world.Sim.Health;
            world.Teleport(spawned.Position.X + 1.4f, spawned.Position.Z);
            world.Step();

            // La moitié de 100 points de vie, pas toute la vie.
            GameEvent healed = Assert.Single(world.Of(GameEventKind.PlayerHealed));
            Assert.Equal(50, healed.Amount);
            Assert.Equal(before + 50, healed.Detail);
            Assert.Equal(before + 50, world.Sim.Health);
        }

        [Fact]
        public void Two_weapon_crates_lend_two_weapons_at_once()
        {
            SimWorld world = World();
            world.Backend.QueueEncounter(new[] { RobotType.Soldier }, WeaponId.AssaultRifle);
            world.Backend.QueueEncounter(new[] { RobotType.Soldier }, WeaponId.SniperRifle);
            world.StartFirstGroup();
            for (int crate = 1; crate <= 2; crate++)
            {
                Assert.True(world.StepUntil(() => Crates(world).Count >= crate, 5));
                GameEvent spawned = Crates(world)[crate - 1];
                world.Teleport(spawned.Position.X, spawned.Position.Z);
                world.Step();
                Assert.True(world.StepUntil(() => world.Sim.Robots.Count == 1 && world.Sim.Robots[0].State != RobotState.Arriving, 5));
                Assert.True(world.Kill(world.Sim.Robots[0].Id));
                Assert.Equal(0, world.Count(GameEventKind.PlayerDied));
                if (crate == 1)
                {
                    Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 2, 45));
                }
            }

            // Annexe A : fusil d'assaut prêté avec 60 munitions, fusil de précision avec 10, jusqu'à la mort.
            // Les deux prêts tiennent en même temps, et aucun n'est un déblocage.
            Assert.True(world.Sim.HasWeapon(WeaponId.AssaultRifle));
            Assert.True(world.Sim.HasWeapon(WeaponId.SniperRifle));
            Assert.Equal(10, world.Sim.MagazineOf(WeaponId.SniperRifle) + world.Sim.ReserveOf(WeaponId.SniperRifle));
            Assert.DoesNotContain(WeaponId.AssaultRifle, world.Sim.UnlockedWeapons);
            Assert.DoesNotContain(WeaponId.SniperRifle, world.Sim.UnlockedWeapons);
        }

        private static System.Collections.Generic.List<GameEvent> Crates(SimWorld world)
        {
            return world.Of(GameEventKind.PickupSpawned).FindAll(e => e.Detail == (int)PickupType.WeaponCrate);
        }

        [Fact]
        public void An_unclaimed_pickup_disappears_after_120_seconds()
        {
            // Couloir de 0,8 m de large : trop étroit pour qu'un robot y apparaisse (0,5 m de dégagement),
            // le joueur n'y est donc jamais dérangé. Niveau 3 : le fusil d'assaut part réserve vide, sous
            // les 25 % de la réserve maximale, et une caisse de munitions apparaît aussitôt.
            var corridor = new FakeWorldGeometry(-0.4f, -6f, 0.4f, 6f);
            corridor.AddWalls(2.5f);
            corridor.PlayerPosition = new Vector3(0.1f, 1.6f, -5.5f);
            var world = new SimWorld(corridor, options: new GameSimulationOptions { TotalXp = 900 });

            world.Step(91);
            GameEvent spawned = Assert.Single(world.Of(GameEventKind.PickupSpawned));
            Assert.Equal((int)PickupType.AmmoCrate, spawned.Detail);
            Assert.Equal(120f, SimWorld.Config.Pickups.DespawnSeconds);

            // 120 s à 30 Hz : exactement 3 600 pas après son apparition, ni un de moins ni un de plus.
            world.Step(3599);
            Assert.Equal(0, world.Count(GameEventKind.PickupDespawned));
            world.Step();

            // Une caisse disparue est remplacée : la réserve est toujours sous le seuil.
            GameEvent despawned = Assert.Single(world.Of(GameEventKind.PickupDespawned));
            Assert.Equal(spawned.Id, despawned.Id);
            Assert.Equal(spawned.Step + 3600, despawned.Step);
            Assert.Equal(spawned.Id + 1, world.Of(GameEventKind.PickupSpawned)[1].Id);
            Assert.Equal(0, world.Sim.PickupsCollected);
        }

        [Fact]
        public void An_ammo_crate_refills_the_reserve_of_the_assault_rifle_by_60()
        {
            SimWorld world = Fight(900, RobotType.Scout);
            Assert.True(world.Sim.HasWeapon(WeaponId.AssaultRifle));
            Assert.False(world.Sim.HasWeapon(WeaponId.SniperRifle));
            Assert.Equal(0, world.Sim.ReserveOf(WeaponId.AssaultRifle));
            Assert.Null(world.Sim.ReserveOf(WeaponId.Pistol));

            world.Step();
            GameEvent crate = world.Of(GameEventKind.PickupSpawned).Single(e => e.Detail == (int)PickupType.AmmoCrate);
            world.Teleport(crate.Position.X, crate.Position.Z);
            world.Step();

            Assert.Equal(60, world.Sim.ReserveOf(WeaponId.AssaultRifle));
            Assert.Equal(1, world.Sim.PickupsCollected);
        }

        [Fact]
        public void Weapon_inputs_reach_the_arsenal()
        {
            // Annexe A : niveau 8 à 8 400 points d'expérience ; changement d'arme 0,5 s ; zoom ×3, dispersion 0,1°.
            SimWorld world = World(totalXp: 8400);
            world.Step(91);
            Assert.Equal(8, world.Sim.Level);
            Assert.Equal(WeaponId.Pistol, world.Sim.Weapon);
            Assert.Equal(12, world.Sim.Magazine);
            Assert.Null(world.Sim.Reserve);
            Assert.Equal(1f, world.Sim.SpreadDegrees);

            world.Step(new PlayerInput(switchTo: WeaponId.SniperRifle));
            Assert.True(world.Sim.IsSwitchingWeapon);
            world.Step(15, new PlayerInput(zoom: true));
            Assert.False(world.Sim.IsSwitchingWeapon);
            Assert.Equal(WeaponId.SniperRifle, world.Sim.Weapon);
            Assert.Equal(3f, world.Sim.ZoomFactor);
            Assert.Equal(0.1f, world.Sim.SpreadDegrees);
            Assert.Equal(5, world.Sim.Magazine);
            Assert.Equal(0, world.Sim.Reserve);

            world.Step(new PlayerInput(switchTo: WeaponId.Pistol));
            world.Step(15);
            world.Step(new PlayerInput(triggerHeld: true, triggerPressed: true));
            world.Step(new PlayerInput(reload: true));
            Assert.True(world.Sim.IsReloading);
            Assert.Equal(11, world.Sim.Magazine);
            world.Step(SimWorld.Steps(1.2));
            Assert.False(world.Sim.IsReloading);
            Assert.Equal(12, world.Sim.Magazine);
        }

        [Fact]
        public void A_level_gained_is_announced_at_once_and_unlocks_its_weapon()
        {
            // Annexe A : niveau 3 à 900 points d'expérience, fusil d'assaut au niveau 3.
            SimWorld world = Fight(890, RobotType.Scout);
            world.Backend.LatencySteps = 30;
            world.StepUntil(() => world.Count(GameEventKind.RobotArrived) == 1, 5);
            Assert.Equal(2, world.Sim.Level);
            Assert.False(world.Sim.HasWeapon(WeaponId.AssaultRifle));

            Assert.True(world.Kill(1));

            Assert.Equal(3, Assert.Single(world.Of(GameEventKind.LevelUp)).Amount);
            Assert.Equal(WeaponId.AssaultRifle, Assert.Single(world.Of(GameEventKind.WeaponUnlocked)).Weapon);
            Assert.Equal(3, world.Sim.Level);
            Assert.Equal(900, world.Sim.TotalXp);
            Assert.Equal(890, world.Sim.ConfirmedXp);
            Assert.True(world.Sim.HasWeapon(WeaponId.AssaultRifle));
            Assert.Equal(30, world.Sim.MagazineOf(WeaponId.AssaultRifle));
            Assert.Contains(WeaponId.AssaultRifle, world.Sim.UnlockedWeapons);

            // La réponse du serveur confirme, sans rien annoncer une seconde fois.
            world.Step(31);
            Assert.Equal(900, world.Sim.ConfirmedXp);
            Assert.Equal(3, world.Sim.LastReward!.Level);
            Assert.Single(world.Of(GameEventKind.LevelUp));
            Assert.Single(world.Of(GameEventKind.WeaponUnlocked));
        }

        [Fact]
        public void The_server_reward_replaces_the_local_prediction()
        {
            var backend = new StubBackend
            {
                OnComplete = summary => Task.FromResult(BackendResult<EncounterReward>.Success(
                    new EncounterReward { Points = 4, XpTotal = 894, Level = 2, StreakScore = 4, Multiplier = 1.1f })),
            };

            SimWorld world = KillOneScout(backend, 890);
            Assert.Equal(900, world.Sim.TotalXp);
            Assert.Equal(3, world.Sim.Level);
            world.Step();

            // Le serveur n'a crédité que 4 points : son total et son niveau font foi.
            GameEvent reward = Assert.Single(world.Of(GameEventKind.RewardReceived));
            Assert.True(reward.Flag);
            Assert.Equal(4, reward.Amount);
            Assert.Equal(2, reward.Detail);
            Assert.Equal(894, world.Sim.TotalXp);
            Assert.Equal(894, world.Sim.ConfirmedXp);
            Assert.Equal(2, world.Sim.Level);
            Assert.Equal(4, world.Sim.LastReward!.StreakScore);

            // Le score de série et le multiplicateur suivent le serveur aussi ; l'arme déjà débloquée le reste.
            Assert.Equal(4, world.Sim.StreakScore);
            Assert.Equal(4, world.Sim.RecordedStreakScore);
            Assert.Equal(4, world.Sim.BestStreakScore);
            Assert.Equal(1.1f, world.Sim.Multiplier);
            Assert.True(world.Sim.HasWeapon(WeaponId.AssaultRifle));
            Assert.Contains(WeaponId.AssaultRifle, world.Sim.UnlockedWeapons);
        }

        [Fact]
        public void A_server_level_above_the_prediction_is_announced_with_its_weapons()
        {
            var backend = new StubBackend
            {
                OnComplete = summary => Task.FromResult(BackendResult<EncounterReward>.Success(
                    new EncounterReward { Points = 10, XpTotal = 1800, Level = 4, StreakScore = 10, Multiplier = 1.1f })),
            };

            SimWorld world = KillOneScout(backend, 0);
            Assert.Equal(1, world.Sim.Level);
            world.Step();

            // Annexe A : 1 800 points = niveau 4 ; fusil d'assaut au niveau 3. Niveaux 2, 3 et 4 annoncés, dans l'ordre.
            Assert.Equal("2, 3, 4", string.Join(", ", world.Of(GameEventKind.LevelUp).ConvertAll(e => e.Amount)));
            Assert.Equal(WeaponId.AssaultRifle, Assert.Single(world.Of(GameEventKind.WeaponUnlocked)).Weapon);
            Assert.Equal(4, world.Sim.Level);
            Assert.Equal(1800, world.Sim.TotalXp);
            Assert.True(world.Sim.HasWeapon(WeaponId.AssaultRifle));
        }

        [Fact]
        public void A_reward_that_arrives_during_the_next_group_keeps_what_that_group_has_already_scored()
        {
            var first = new TaskCompletionSource<BackendResult<EncounterReward>>();
            var backend = new StubBackend();
            backend.OnComplete = summary => backend.Summaries.Count == 1 ? first.Task : new TaskCompletionSource<BackendResult<EncounterReward>>().Task;

            // Délai de garde de 2 minutes : la réponse à la première rencontre est encore attendue pendant la deuxième.
            SimWorld world = KillOneScout(backend, 0, backendTimeoutSeconds: 120);
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 2, 45));
            world.StepUntil(() => world.Count(GameEventKind.RobotArrived) == 2, 5);
            Assert.True(world.Kill(1));
            Assert.Equal(21, world.Sim.TotalXp);
            Assert.Equal(21, world.Sim.StreakScore);

            // La première rencontre n'est créditée que de 4 points : les 11 de la deuxième restent prédits.
            first.SetResult(BackendResult<EncounterReward>.Success(
                new EncounterReward { Points = 4, XpTotal = 4, Level = 1, StreakScore = 4, Multiplier = 1.1f }));
            world.Step();

            Assert.Equal(4, world.Sim.ConfirmedXp);
            Assert.Equal(15, world.Sim.TotalXp);
            Assert.Equal(15, world.Sim.StreakScore);
            Assert.Equal(15, world.Sim.RecordedStreakScore);
            Assert.Equal(2, world.Sim.StreakKills);
        }

        [Fact]
        public void A_rejected_summary_takes_the_predicted_experience_back()
        {
            var backend = new StubBackend
            {
                OnComplete = summary => Task.FromResult(BackendResult<EncounterReward>.Failure(BackendErrorCode.Implausible)),
            };

            SimWorld world = KillOneScout(backend, 890);
            world.Step();

            GameEvent reward = Assert.Single(world.Of(GameEventKind.RewardReceived));
            Assert.False(reward.Flag);
            Assert.Equal((int)BackendErrorCode.Implausible, reward.Detail);
            Assert.Equal(BackendErrorCode.Implausible, world.Sim.LastBackendError);
            Assert.Equal(890, world.Sim.TotalXp);
            Assert.Equal(2, world.Sim.Level);
            Assert.Null(world.Sim.LastReward);
            Assert.Single(backend.Summaries);
        }

        [Fact]
        public void A_connection_lost_before_the_end_of_the_group_still_hands_the_summary_over_and_keeps_the_prediction_unconfirmed()
        {
            var backend = new StubBackend();
            backend.OnRequest = request => Task.FromResult(BackendResult<Encounter>.Success(StubBackend.Encounter("stub", 7, RobotType.Scout)));
            SimWorld world = World(backend: backend);
            world.StartFirstGroup();
            world.StepUntil(() => world.Count(GameEventKind.RobotArrived) == 1, 5);
            backend.OnIsOnline = () => false;

            backend.OnComplete = summary => Task.FromResult(BackendResult<EncounterReward>.Failure(BackendErrorCode.Offline));

            Assert.True(world.Kill(1));
            world.Step();

            // Le résumé d'une rencontre délivrée par le serveur est toujours remis au backend, qui le rejouera.
            Assert.Equal("stub", Assert.Single(backend.Summaries).EncounterId);
            Assert.Equal((int)BackendErrorCode.Offline, Assert.Single(world.Of(GameEventKind.RewardReceived)).Detail);
            Assert.Equal(10, world.Sim.TotalXp);
            Assert.Equal(10, world.Sim.UnconfirmedXp);
            Assert.Equal(0, world.Sim.ConfirmedXp);
            Assert.Equal(10, world.Sim.StreakScore);
        }

        [Fact]
        public void Offline_the_game_goes_on_without_any_summary_or_experience()
        {
            SimWorld world = World(mode: FakeBackendMode.Offline);
            world.StartFirstGroup();
            int robots = world.Sim.Robots.Count;
            world.StepUntil(() => world.Count(GameEventKind.RobotArrived) == robots, 5);

            for (uint id = 1; id <= robots; id++)
            {
                Assert.True(world.Kill(id));
            }

            // Section 5 : hors connexion, groupes locaux, sans score ni progression crédités.
            Assert.True(Assert.Single(world.Of(GameEventKind.GroupEnded)).Flag);
            Assert.Equal(robots, world.Sim.LastSummary!.Kills.Count);
            Assert.Equal(string.Empty, world.Sim.LastSummary.EncounterId);
            Assert.Equal(0, world.Backend.CompleteCalls);
            Assert.Equal(0, world.Count(GameEventKind.RewardReceived));
            Assert.Equal(0, world.Sim.TotalXp);
            Assert.Equal(1, world.Sim.Level);
            Assert.True(world.Sim.StreakScore > 0);

            // Le groupe suivant arrive quand même, un peu plus fort : deuxième de la série.
            Assert.True(world.StepUntil(() => world.Count(GameEventKind.GroupStarted) == 2, 45));
            Assert.Equal(2, world.Sim.Wave);
            Assert.Equal(1, world.Sim.GroupsDestroyedInStreak);
        }
    }
}
