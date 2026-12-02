using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;
using Game.Core.Simulation;
using Game.Core.Testing;
using Game.Presentation;

namespace Game.Perf
{
    /// <summary>
    /// Pas de simulation de <c>Game.Core</c> avec douze robots (section 4 : 12 robots au maximum),
    /// sur la géométrie AR de la scène, et la présentation pure qui le suit, dans l'ordre de
    /// <c>GameSession.Tick</c> : par pas, <c>HudModel</c>, <c>ThreatIndicators</c>,
    /// <c>RobotViewModel.Capture</c>, <c>StreakFeed</c> ; par image, <c>CombatHud</c> puis, pour
    /// chaque robot, <c>RobotAnimator</c> et <c>RobotEffects</c> (ce que calcule <c>RobotView.Apply</c>).
    /// Le joueur ne tire pas : les robots visent, tirent, se mettent à couvert. Toutes les rencontres
    /// demandées sont douze robots ; seuls les pas de combat avec au moins <c>minAlive</c> robots
    /// vivants sont comptés (la simulation n'en met douze que sur plus de 100 m², <c>balance/spawn.json</c>).
    /// La partie est déterministe (même graine, mêmes entrées) : elle est jouée <see cref="Bench.Passes"/>
    /// fois et chaque pas garde son meilleur temps.
    /// </summary>
    internal static class GameBench
    {
        const float Step = (float)GameSimulation.StepSeconds;

        static readonly RobotType[] Group =
        {
            RobotType.Soldier, RobotType.Soldier, RobotType.Soldier, RobotType.Soldier,
            RobotType.Scout, RobotType.Scout, RobotType.Scout,
            RobotType.Brute, RobotType.Brute, RobotType.Brute,
            RobotType.Marksman, RobotType.Marksman,
        };

        /// <summary>Mesures d'un pas : simulation, présentation par pas, seconde image du pas.</summary>
        sealed class Sample
        {
            public readonly double[] Time = new double[3];
            public readonly long[] Bytes = new long[3];
            public int Alive;
        }

        static Sample Copy(Sample sample)
        {
            var copy = new Sample { Alive = sample.Alive };
            Array.Copy(sample.Time, copy.Time, 3);
            Array.Copy(sample.Bytes, copy.Bytes, 3);
            return copy;
        }

        public static void Run(Bench bench, Scene scene, IWorldGeometry geometry, string geometryName, BalanceConfig config, int samples, int minAlive)
        {
            samples = Math.Max(5, (int)(samples * bench.Scale));
            string group = $"Simulation et présentation, 12 robots — {scene.Name}";
            int steps = -1;
            List<Sample> best = null;
            var runs = new List<List<Sample>>();
            for (int pass = 0; pass < bench.Passes; pass++)
            {
                List<Sample> run = Play(scene, geometry, config, samples, minAlive, ref steps);
                runs.Add(run);
                if (best == null)
                {
                    best = run.ConvertAll(Copy);
                    continue;
                }

                if (run.Count != best.Count)
                {
                    throw new InvalidOperationException($"{scene.Name} : partie non reproductible ({run.Count} pas comptés au lieu de {best.Count}).");
                }

                for (int i = 0; i < best.Count; i++)
                {
                    for (int k = 0; k < 3; k++)
                    {
                        best[i].Time[k] = Math.Min(best[i].Time[k], run[i].Time[k]);
                        best[i].Bytes[k] = Math.Min(best[i].Bytes[k], run[i].Bytes[k]);
                    }
                }
            }

            if (best.Count == 0)
            {
                throw new InvalidOperationException($"{scene.Name} : aucun pas de combat à {minAlive} robots ou plus en {steps} pas.");
            }

            double alive = 0;
            foreach (Sample sample in best)
            {
                alive += sample.Alive;
            }

            string[] names =
            {
                "GameSimulation.Step (pas de 1/30 s)",
                "présentation par pas (HUD, flèches, robots affichés, série)",
                "présentation par image (HUD de combat, animations et effets des robots)",
            };
            string[] notes =
            {
                $"{geometryName} ; {alive / best.Count:0.0} robots vivants en moyenne, {steps} pas joués",
                null,
                "deux images par pas (60 Hz)",
            };
            for (int k = 0; k < 3; k++)
            {
                double[][] passes = runs.ConvertAll(r => r.ConvertAll(s => s.Time[k]).ToArray()).ToArray();
                bench.Record(group, names[k], best.ConvertAll(s => s.Time[k]).ToArray(), best.ConvertAll(s => s.Bytes[k]).ToArray(), notes[k], passes);
            }
        }

        /// <summary>Une partie. Au premier passage (<paramref name="steps"/> négatif), jouée jusqu'à
        /// <paramref name="samples"/> pas comptés, et <paramref name="steps"/> reçoit le nombre de
        /// pas joués ; ensuite, jouée sur ce même nombre de pas.</summary>
        static List<Sample> Play(Scene scene, IWorldGeometry geometry, BalanceConfig config, int samples, int minAlive, ref int steps)
        {
            var pose = new FakePlayerPose(scene.Player);
            var backend = new FakeBackend(config, 2026);
            for (int n = 0; n < 200; n++)
            {
                backend.QueueEncounter(Group);
            }

            var sim = new GameSimulation(config, geometry, pose, 16UL, backend);
            var settings = new PresentationSettings();
            var hud = new HudModel(config, settings, sim, geometry, pose);
            var threats = new ThreatIndicators(settings);
            var combat = new CombatHud(config, settings, sim);
            var streak = new StreakFeed(settings, sim);
            var robots = new RobotViewModel(config.Robots);
            var animators = new Dictionary<uint, (RobotAnimator Animator, RobotEffects Effects)>();
            var models = new Dictionary<RobotType, RobotModel>();
            var frustum = new ViewFrustum(60f, 0.5f);
            var watch = new Stopwatch();
            var taken = new List<Sample>();
            int limit = steps >= 0 ? steps : (samples * 40) + (30 * 600);
            int played = 0;
            _ = GC.GetAllocatedBytesForCurrentThread();
            while (played < limit && (steps >= 0 || taken.Count < samples))
            {
                // Le joueur regarde autour de lui : les flèches de menace changent de côté.
                pose.Rotation = Quaternion.CreateFromYawPitchRoll(played / 30f * 0.8f, 0.1f, 0f);
                int alive = Alive(sim.Robots);
                // Les 300 premiers pas (échauffement, croissance des tampons) ne comptent pas.
                bool counted = played >= 300 && sim.State == GameState.Combat && alive >= minAlive;
                var sample = new Sample { Alive = alive };
                backend.AdvanceStep();
                long before = GC.GetAllocatedBytesForCurrentThread();
                watch.Restart();
                sim.Step(default);
                watch.Stop();
                sample.Bytes[0] = GC.GetAllocatedBytesForCurrentThread() - before;
                sample.Time[0] = watch.Elapsed.TotalMilliseconds;

                IReadOnlyList<GameEvent> events = sim.Events;
                before = GC.GetAllocatedBytesForCurrentThread();
                watch.Restart();
                hud.Update(events, Step, false, frustum.VerticalFovDegrees);
                threats.Update(sim.Robots, events, pose.Position, pose.Rotation, frustum, Step);
                robots.Capture(sim.Robots, pose.Position);
                streak.Update(events, Step);
                for (int e = 0; e < events.Count; e++)
                {
                    if (events[e].Kind == GameEventKind.RobotHit)
                    {
                        robots.ObserveHit(events[e].Id, events[e].Position, events[e].Flag);
                    }
                }

                watch.Stop();
                sample.Bytes[1] = GC.GetAllocatedBytesForCurrentThread() - before;
                sample.Time[1] = watch.Elapsed.TotalMilliseconds;
                sim.ClearEvents();
                for (int i = 0; i < robots.Robots.Count; i++)
                {
                    // Création des animateurs hors mesure : c'est RobotView.Create, à l'arrivée du robot.
                    RobotDisplay display = robots.Robots[i];
                    if (!animators.ContainsKey(display.Id))
                    {
                        if (!models.TryGetValue(display.Type, out RobotModel model))
                        {
                            model = RobotModels.Build(display.Config);
                            models.Add(display.Type, model);
                        }

                        animators.Add(display.Id, (new RobotAnimator(model, config.Robots), new RobotEffects(model, config.Robots)));
                    }
                }

                // Deux images de rendu par pas (60 Hz) : la seconde est mesurée.
                for (int image = 0; image < 2; image++)
                {
                    float alpha = image == 0 ? 0.5f : 1f;
                    before = GC.GetAllocatedBytesForCurrentThread();
                    watch.Restart();
                    combat.Update(pose.Position, pose.Rotation, frustum);
                    for (int i = 0; i < robots.Robots.Count; i++)
                    {
                        RobotDisplay display = robots.Robots[i];
                        (RobotAnimator animator, RobotEffects effects) = animators[display.Id];
                        animator.Update(display, alpha, Step / 2f);
                        effects.Update(display, animator, alpha, Step / 2f);
                    }

                    watch.Stop();
                    sample.Bytes[2] = GC.GetAllocatedBytesForCurrentThread() - before;
                    sample.Time[2] = watch.Elapsed.TotalMilliseconds;
                }

                if (counted)
                {
                    taken.Add(sample);
                }

                played++;
            }

            steps = played;
            return taken;
        }

        static int Alive(IReadOnlyList<Robot> robots)
        {
            int count = 0;
            for (int i = 0; i < robots.Count; i++)
            {
                count += robots[i].State != RobotState.Destroyed ? 1 : 0;
            }

            return count;
        }
    }
}
