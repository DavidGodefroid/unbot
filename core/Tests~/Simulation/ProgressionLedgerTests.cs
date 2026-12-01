using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Simulation;
using Xunit;

namespace Game.Core.Tests.GameLoop
{
    /// <summary>Réconciliation de l'expérience locale avec le serveur (section 5, « Solo ») :
    /// le serveur fait foi, la prédiction locale ne sert qu'en attendant sa réponse.</summary>
    public class ProgressionLedgerTests
    {
        private static readonly BalanceConfig Config = BalanceLoader.LoadFromDirectory(BalanceSpecTests.BalanceDirectory);

        private static ProgressionLedger Ledger(long totalXp = 0)
        {
            return new ProgressionLedger(Config.Progression, Config.Weapons, totalXp);
        }

        [Fact]
        public void Starts_from_the_profile()
        {
            ProgressionLedger ledger = Ledger(950);

            // Annexe A : 300 × n pour passer du niveau n au suivant, soit 900 au total pour le niveau 3.
            Assert.Equal(3, ledger.Level);
            Assert.Equal(950, ledger.TotalXp);
            Assert.Equal(950, ledger.ServerXp);
            Assert.Equal(0, ledger.PendingXp);
            Assert.Equal(1800, ledger.XpNextLevel);
        }

        [Fact]
        public void A_prediction_shows_at_once_and_stays_pending()
        {
            ProgressionLedger ledger = Ledger(290);

            long gained = ledger.AddPredicted(25);

            Assert.Equal(25, gained);
            Assert.Equal(315, ledger.TotalXp);
            Assert.Equal(290, ledger.ServerXp);
            Assert.Equal(25, ledger.PendingXp);
            Assert.Equal(2, ledger.Level);
        }

        [Fact]
        public void A_reward_equal_to_the_prediction_changes_nothing()
        {
            ProgressionLedger ledger = Ledger(290);
            long predicted = ledger.AddPredicted(25);

            ledger.Confirm(predicted, new EncounterReward { XpTotal = 315, Level = 2 });

            Assert.Equal(315, ledger.TotalXp);
            Assert.Equal(315, ledger.ServerXp);
            Assert.Equal(0, ledger.PendingXp);
            Assert.Equal(2, ledger.Level);
        }

        [Fact]
        public void The_server_total_replaces_a_different_prediction()
        {
            ProgressionLedger ledger = Ledger(290);
            long predicted = ledger.AddPredicted(25);

            ledger.Confirm(predicted, new EncounterReward { XpTotal = 295, Level = 1 });

            Assert.Equal(295, ledger.TotalXp);
            Assert.Equal(1, ledger.Level);
        }

        [Fact]
        public void The_server_level_wins_even_when_it_differs_from_the_local_formula()
        {
            ProgressionLedger ledger = Ledger();

            ledger.Confirm(0, new EncounterReward { XpTotal = 100, Level = 4 });
            Assert.Equal(4, ledger.Level);

            ledger.Confirm(0, new EncounterReward { XpTotal = 100, Level = 99 });
            Assert.Equal(30, ledger.Level);

            ledger.Confirm(0, new EncounterReward { XpTotal = -5, Level = 0 });
            Assert.Equal(1, ledger.Level);
            Assert.Equal(0, ledger.TotalXp);
        }

        [Fact]
        public void A_rejected_encounter_loses_its_prediction_and_the_level_it_gave()
        {
            ProgressionLedger ledger = Ledger(290);
            long predicted = ledger.AddPredicted(25);
            Assert.Equal(2, ledger.Level);

            ledger.Reject(predicted);

            Assert.Equal(290, ledger.TotalXp);
            Assert.Equal(0, ledger.PendingXp);
            Assert.Equal(1, ledger.Level);
        }

        [Fact]
        public void A_reward_that_arrives_during_the_next_encounter_keeps_that_encounter_prediction()
        {
            ProgressionLedger ledger = Ledger();
            long first = ledger.AddPredicted(100);
            long second = ledger.AddPredicted(250);

            // Le serveur n'a crédité que 80 pour la première rencontre.
            ledger.Confirm(first, new EncounterReward { XpTotal = 80, Level = 1 });

            Assert.Equal(80, ledger.ServerXp);
            Assert.Equal(250, ledger.PendingXp);
            Assert.Equal(330, ledger.TotalXp);
            Assert.Equal(2, ledger.Level);

            ledger.Reject(second);
            Assert.Equal(80, ledger.TotalXp);
            Assert.Equal(1, ledger.Level);
        }

        [Fact]
        public void Totals_saturate_instead_of_overflowing()
        {
            ProgressionLedger ledger = Ledger();
            long predicted = ledger.AddPredicted(1000);

            ledger.Confirm(0, new EncounterReward { XpTotal = long.MaxValue, Level = 30 });

            Assert.Equal(long.MaxValue, ledger.TotalXp);
            Assert.Null(ledger.XpNextLevel);
            ledger.Reject(predicted + 5);
            Assert.Equal(0, ledger.PendingXp);
        }
    }
}
