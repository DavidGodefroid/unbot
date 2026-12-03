using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Combat;
using Game.Core.Contracts;
using NUnit.Framework;
using static Game.App.Tests.SquadSessionTests;

namespace Game.App.Tests
{
    /// <summary>
    /// Objets proposés par l'hôte d'escouade (issue #22) : la session donne à <c>SquadHostSimulation</c> la vie
    /// de chaque siège (<c>ScoreUpdate.health</c>) et la réserve de l'hôte, calculée comme le serveur ; elle lui
    /// transmet chaque <c>PickupGranted</c>. Sans état connu, rien n'est proposé.
    /// </summary>
    public sealed class SquadHostPickupTests
    {
        private static readonly Vector3 Teammate = new Vector3(1.5f, SquadYard.StandingEye, -3.2f);

        [Test]
        public void A_medkit_is_proposed_next_to_a_teammate_whose_health_drops_below_the_threshold()
        {
            var rig = Host(level: 1);
            int below = SessionRig.Balance.Pickups.MedkitHealthBelow;
            rig.Arrive(new ServerFrameMessage { Scores = new[] { Score(2, below) } });
            Steps(rig, 30);
            Assert.IsEmpty(Proposed(rig), "au seuil : pas de trousse");
            Assert.AreEqual(below, Seat(rig, 2).Health, "vie du ScoreUpdate");
            Assert.IsNull(Seat(rig, 1).Health, "l'hôte n'a pas encore de ScoreUpdate");

            rig.Arrive(new ServerFrameMessage { Scores = new[] { Score(2, below - 1), Score(1, 100) } });
            Steps(rig, 30);
            PickupData medkit = Proposed(rig).Single();
            Assert.AreEqual(PickupType.Medkit, medkit.Type);
            Assert.Less(Vector2.Distance(new Vector2(Teammate.X, Teammate.Z), new Vector2(medkit.Position.X, medkit.Position.Z)), SessionRig.Balance.Pickups.IndoorDistanceMeters.Max + 0.01f, "posée près du blessé");
            Assert.AreEqual((int?)100, Seat(rig, 1).Health);
            Assert.IsNull(Seat(rig, 2).AmmoReserveFraction, "réserve d'un coéquipier : inconnue");
        }

        [Test]
        public void An_ammo_crate_is_proposed_for_the_host_and_its_grant_counts_at_once()
        {
            var rig = Host(level: 3);
            Steps(rig, 30);
            Assert.AreEqual(1f, Seat(rig, 1).AmmoReserveFraction, "pistolet : réserve illimitée, comme le serveur");
            Assert.IsEmpty(Proposed(rig));

            rig.Step(Standing(), new WeaponInput(switchTo: WeaponId.AssaultRifle));
            Steps(rig, 30);
            Assert.AreEqual(0f, Seat(rig, 1).AmmoReserveFraction, "fusil d'assaut, réserve vide");
            PickupData crate = Proposed(rig).Single();
            Assert.AreEqual(PickupType.AmmoCrate, crate.Type);
            Assert.AreEqual(crate.PickupId, rig.Session.HostSimulation.ActivePickups.Single().PickupId);

            rig.Arrive(new WaveStateMessage { Wave = 1, Phase = MatchPhase.Encounter, Spawns = Encounter().Spawns, Pickups = new[] { crate } });
            rig.Arrive(new PickupGrantedMessage { PickupId = crate.PickupId, Seat = 1 });
            int before = rig.Match.Sent.Count;
            rig.Step(Standing());
            WeaponConfig rifle = SessionRig.Balance.Weapons[WeaponId.AssaultRifle];
            Assert.AreEqual((float)rifle.AmmoCrateRefill / rifle.ReserveMax.Value, Seat(rig, 1).AmmoReserveFraction.Value, 1e-6f, "réserve à jour dans le pas même");
            Assert.IsEmpty(rig.Session.HostSimulation.ActivePickups, "objet donné : retiré de la simulation");
            Steps(rig, 30);
            Assert.IsEmpty(Proposed(rig, before), "réserve au-dessus du seuil : pas d'autre caisse");
        }

        [Test]
        public void Nothing_is_proposed_without_a_known_health_or_reserve()
        {
            var rig = Host(level: 1);
            Steps(rig, 30 * 3);
            Assert.IsEmpty(Proposed(rig));
            Assert.IsNull(Seat(rig, 2).Health);
            Assert.IsNull(Seat(rig, 2).AmmoReserveFraction);
        }

        [Test]
        public void A_new_host_forgets_the_pickups_already_granted()
        {
            var rig = new Rig(YawFrame.Identity, "u1");
            var medkit = new PickupData { PickupId = 4, Type = PickupType.Medkit, Position = new Vector3(1, 0, 1) };
            rig.Arrive(new WaveStateMessage { Wave = 1, Phase = MatchPhase.Scanning, Pickups = new[] { medkit } });
            rig.Arrive(new PickupGrantedMessage { PickupId = 4, Seat = 2 });
            rig.Match.SetHost("u1");
            rig.Step(Standing());
            rig.Step(Standing());
            Assert.IsEmpty(rig.Session.HostSimulation.ActivePickups, "donné avant la prise d'hôte");
        }

        [Test]
        public void The_reserve_fraction_follows_the_server_rule()
        {
            var arsenal = new PlayerArsenal(SessionRig.Balance.Weapons, 3);
            Assert.AreEqual(1f, SquadSession.ReserveFractionAsServer(arsenal, WeaponId.SniperRifle), "arme absente");
            Assert.AreEqual(1f, SquadSession.ReserveFractionAsServer(arsenal, WeaponId.Pistol), "réserve illimitée");
            Assert.AreEqual(0f, SquadSession.ReserveFractionAsServer(arsenal, WeaponId.AssaultRifle));
            arsenal.AddAmmoCrate();
            Assert.AreEqual(60f / 180f, SquadSession.ReserveFractionAsServer(arsenal, WeaponId.AssaultRifle), 1e-6f);

            // reserve_max à 0 (admis par le schéma) : 1 comme le serveur, pas une division par zéro ; à 1 : une vraie part.
            string dir = BalanceDirectory();
            BalanceConfig tiny = BalanceLoader.Load(file =>
            {
                string text = File.ReadAllText(Path.Combine(dir, file));
                return file == BalanceLoader.WeaponsFile ? text.Replace("\"reserve_max\": 180", "\"reserve_max\": 0").Replace("\"reserve_max\": 30", "\"reserve_max\": 1") : text;
            });
            var small = new PlayerArsenal(tiny.Weapons, 99);
            Assert.AreEqual((0, 1), (tiny.Weapons[WeaponId.AssaultRifle].ReserveMax, tiny.Weapons[WeaponId.SniperRifle].ReserveMax));
            Assert.AreEqual(1f, SquadSession.ReserveFractionAsServer(small, WeaponId.AssaultRifle));
            Assert.AreEqual(0f, SquadSession.ReserveFractionAsServer(small, WeaponId.SniperRifle), "réserve maximale de 1, vide");
        }

        private static string BalanceDirectory()
        {
            foreach (string start in new[] { Environment.GetEnvironmentVariable("UNBOT_ROOT"), Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                for (DirectoryInfo at = string.IsNullOrEmpty(start) ? null : new DirectoryInfo(start); at != null; at = at.Parent)
                {
                    string candidate = Path.Combine(at.FullName, "balance");
                    if (File.Exists(Path.Combine(candidate, BalanceLoader.WeaponsFile)))
                    {
                        return candidate;
                    }
                }
            }

            throw new DirectoryNotFoundException("balance/ introuvable");
        }

        /// <summary>Hôte u1 au niveau donné, coéquipier u2 vu en <see cref="Teammate"/>, groupe en rencontre
        /// reçu après la prise d'hôte (pas de migration : aucune attente avant la première trousse). La cour est
        /// fermée au nord pour être « intérieure » : objets posés à 3–8 m, qu'elle peut contenir.</summary>
        private static Rig Host(int level)
        {
            var rig = new Rig(YawFrame.Identity, "u1", level);
            rig.Yard.AddBox(new Vector3(-7f, 0f, 2f), new Vector3(7f, 2.5f, 6f));
            Assert.Less(rig.Yard.PlayableArea, SessionRig.Balance.Pickups.OutdoorMinPlayableAreaSquareMeters);
            rig.Arrive(new WaveStateMessage { Wave = 1, Phase = MatchPhase.Scanning });
            rig.Arrive(new ServerFrameMessage { Players = new[] { new PlayerStateMessage { Seat = 2, Position = Teammate } } });
            rig.Match.SetHost("u1");
            rig.Step(Standing()); // HostChanged est levé par Update, à la fin du pas : pris au pas suivant
            rig.Step(Standing());
            Assert.IsTrue(rig.Session.IsHost);
            rig.Arrive(Encounter());
            rig.Step(Standing());
            return rig;
        }

        private static WaveStateMessage Encounter() => new WaveStateMessage
        {
            Wave = 1, Phase = MatchPhase.Encounter, ThreatLevel = 3,
            Spawns = new[] { new RobotSpawnData { RobotId = 1, Type = RobotType.Soldier }, new RobotSpawnData { RobotId = 2, Type = RobotType.Scout } },
        };

        private static ScoreUpdateMessage Score(uint seat, int health) => new ScoreUpdateMessage { Seat = seat, Health = health };

        private static void Steps(Rig rig, int count)
        {
            for (int i = 0; i < count; i++)
            {
                rig.Step(Standing());
            }
        }

        private static Game.Core.Simulation.SquadSeatState Seat(Rig rig, uint seat) => rig.Session.HostSeats.Single(s => s.Seat == seat);

        private static List<PickupData> Proposed(Rig rig, int from = 0) => rig.Match.Sent.Skip(from).OfType<PlacementReportMessage>()
            .Where(p => p.Pickups != null).SelectMany(p => p.Pickups).ToList();
    }
}
