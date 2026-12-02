using System;
using System.Linq;
using System.Numerics;
using Game.Core.Contracts;
using Game.Core.Spawning;
using Game.Presentation;
using NUnit.Framework;
using static Game.App.Tests.SquadSessionTests;

namespace Game.App.Tests
{
    /// <summary>
    /// Objets à ramasser en escouade (section 5, annexe D) : affichés d'après <c>WaveState.pickups</c> dans
    /// le repère local, réclamés à portée (<c>PickupClaim</c>) seulement s'ils servent, et appliqués à
    /// l'arsenal du joueur à qui le serveur les donne (<c>PickupGranted</c>), comme sur le serveur.
    /// </summary>
    public sealed class SquadPickupTests
    {
        private static readonly YawFrame Guest = new YawFrame(0.52f, new Vector3(2f, 0, -1f));
        private static readonly Vector3 Near = new Vector3(-0.5f, 0f, -2.4f);
        private static readonly Vector3 Far = new Vector3(4f, 0f, 4f);

        [Test]
        public void Placed_pickups_are_shown_in_the_local_frame_and_unplaced_or_granted_ones_are_not()
        {
            var rig = new Rig(Guest, level: 3);
            rig.Arrive(Wave(Ammo(1, Far), Medkit(2, Vector3.Zero), Crate(3, Far + Vector3.UnitX, WeaponId.SniperRifle)));
            rig.Step(Standing());
            Assert.AreEqual(new uint[] { 1, 3 }, rig.Session.Pickups.Select(p => p.PickupId).ToArray(), "l'objet sans position n'est pas encore placé");
            PickupEvent crate = rig.Session.Pickups[1];
            Assert.Less(Vector3.Distance(Guest.SquadToLocal(Far + Vector3.UnitX), crate.Position), 1e-4f);
            Assert.AreEqual((PickupType.WeaponCrate, (WeaponId?)WeaponId.SniperRifle, 10), (crate.Type, crate.Weapon, crate.LoanAmmo));

            rig.Arrive(new PickupGrantedMessage { PickupId = 1, Seat = 1 });
            rig.Step(Standing());
            Assert.AreEqual(3u, rig.Session.Pickups.Single().PickupId, "donné à un autre : il disparaît");
            Assert.IsEmpty(rig.Session.Collected);
            Assert.AreEqual(0, rig.Session.Arsenal.Reserve(WeaponId.AssaultRifle), "et ne remplit rien ici");

            var (combat, _) = SquadCombatHudTests.Hud(rig);
            combat.Update(Guest.SquadToLocal(Standing().Position), Quaternion.Identity, new ViewFrustum(60f, 0.5f));
            Assert.AreEqual(1, combat.MarkerCount, "marqueur avec sa distance");
            Assert.AreEqual(PickupType.WeaponCrate, combat.Markers[0].Type);

            rig.Arrive(Wave(2, Ammo(1, Far)));
            rig.Step(Standing());
            Assert.AreEqual(1u, rig.Session.Pickups.Single().PickupId, "groupe suivant : mêmes identifiants, objets neufs");
        }

        [Test]
        public void A_pickup_in_reach_is_claimed_only_if_useful_and_at_most_once_a_second()
        {
            var rig = new Rig(Guest, level: 3);
            rig.Arrive(Wave(Medkit(1, Near), Ammo(2, Near + new Vector3(0.3f, 0, 0)), Crate(3, Far, WeaponId.SniperRifle)));
            rig.Step(Standing());
            Assert.AreEqual(new uint[] { 2 }, Claims(rig), "vie pleine : la trousse ne sert à rien ; caisse d'arme hors de portée");

            for (int i = 0; i < 29; i++)
            {
                rig.Step(Standing());
            }

            Assert.AreEqual(1, Claims(rig).Length, "pas de nouvelle demande avant une seconde");
            rig.Step(Standing());
            Assert.AreEqual(new uint[] { 2, 2 }, Claims(rig), "sans réponse, elle est refaite");

            rig.Arrive(new ServerFrameMessage { Scores = new[] { new ScoreUpdateMessage { Seat = 2, Health = 40 } } });
            rig.Step(Standing());
            Assert.AreEqual(1u, Claims(rig).Last(), "blessé : la trousse sert");
        }

        [Test]
        public void No_claim_in_pause_or_on_the_ground()
        {
            var rig = new Rig(Guest, level: 3);
            rig.Arrive(Wave(Ammo(2, Near)));
            rig.Session.Paused = true;
            rig.Step(Standing());
            Assert.IsEmpty(Claims(rig), "le serveur refuse un joueur en pause");
            Assert.AreEqual(1, rig.Session.Pickups.Count, "il voit toujours l'objet");

            rig.Session.Paused = false;
            rig.Arrive(new ServerFrameMessage { Downed = new[] { new DownedStateMessage { Seat = 2, RemainingMs = 45000 } } });
            rig.Step(Standing());
            Assert.IsEmpty(Claims(rig), "à terre : rien");
        }

        [Test]
        public void A_granted_crate_fills_the_reserves_or_loans_its_weapon_as_on_the_server()
        {
            var rig = new Rig(Guest, level: 3);
            rig.Arrive(Wave(Ammo(2, Near), Crate(3, Near, WeaponId.SniperRifle)));
            rig.Step(Standing());
            rig.Arrive(new PickupGrantedMessage { PickupId = 2, Seat = 2 });
            rig.Arrive(new PickupGrantedMessage { PickupId = 3, Seat = 2 });
            rig.Step(Standing());

            int refill = SessionRig.Balance.Weapons[WeaponId.AssaultRifle].AmmoCrateRefill;
            Assert.AreEqual(refill, rig.Session.Arsenal.Reserve(WeaponId.AssaultRifle));
            Assert.IsTrue(rig.Session.Arsenal.IsLoaned(WeaponId.SniperRifle));
            Assert.AreEqual(5, rig.Session.Arsenal.Magazine(WeaponId.SniperRifle), "chargeur d'abord");
            Assert.AreEqual(5, rig.Session.Arsenal.Reserve(WeaponId.SniperRifle), "le reste en réserve");
            Assert.AreEqual(new[] { PickupType.AmmoCrate, PickupType.WeaponCrate }, rig.Session.Collected.Select(c => c.Type).ToArray());
            Assert.IsEmpty(rig.Session.Pickups);
            rig.Step(Standing());
            Assert.IsEmpty(rig.Session.Collected, "un ramassage ne sonne qu'une fois");
        }

        [Test]
        public void The_squad_combat_hud_with_pickups_allocates_nothing_per_frame()
        {
            var rig = new Rig(Guest, level: 8);
            var (combat, _) = SquadCombatHudTests.Hud(rig);
            rig.Arrive(Wave(Ammo(1, Far), Crate(3, Near, WeaponId.SniperRifle)));
            rig.Step(Standing());
            Vector3 eye = Guest.SquadToLocal(Standing().Position);
            Assert.AreEqual(0L, SquadCombatHudTests.AllocatedBy(() => combat.Update(eye, Quaternion.Identity, new ViewFrustum(60f, 0.5f))));
        }

        private static uint[] Claims(Rig rig) => rig.Match.SentOf<PickupClaimMessage>().Select(c => c.PickupId).ToArray();

        private static WaveStateMessage Wave(params PickupData[] pickups) => Wave(1, pickups);

        private static WaveStateMessage Wave(uint wave, params PickupData[] pickups) => new WaveStateMessage
        {
            Wave = wave, Phase = MatchPhase.Encounter, Pickups = pickups,
            Spawns = new[] { new RobotSpawnData { RobotId = 1, Type = Game.Core.Contracts.RobotType.Soldier } },
        };

        private static PickupData Ammo(uint id, Vector3 at) => new PickupData { PickupId = id, Type = PickupType.AmmoCrate, Position = at };

        private static PickupData Medkit(uint id, Vector3 at) => new PickupData { PickupId = id, Type = PickupType.Medkit, Position = at };

        private static PickupData Crate(uint id, Vector3 at, WeaponId weapon) => new PickupData { PickupId = id, Type = PickupType.WeaponCrate, Position = at, Weapon = weapon };
    }
}
