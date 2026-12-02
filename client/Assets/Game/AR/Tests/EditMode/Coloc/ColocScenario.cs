using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Coloc;
using Pose = Game.Core.Contracts.Pose;

namespace Game.AR.Tests
{
    /// <summary>
    /// Deux téléphones simulés : l'hôte publie la pose de son code toutes les
    /// <see cref="SendInterval"/> secondes, datée de son image ; le transport la livre
    /// <see cref="Latency"/> secondes plus tard ; le nouveau joueur voit le même code à chaque
    /// image, dans son repère (<see cref="ColocTestKit.TrueJToH"/>).
    /// </summary>
    sealed class ColocScenario
    {
        public const float QrSide = 0.062f;

        public readonly FakeColocalizationLink Link = new FakeColocalizationLink();
        public readonly FakeServerClock Clock = new FakeServerClock();
        public readonly ColocalizationSession Session;
        public double Now;
        public double Frame = 1.0 / 30.0;
        public double Latency = 0.05;
        public double SendInterval = 0.1;

        /// <summary>Retard de l'image de l'hôte sur celle du nouveau joueur, en secondes.</summary>
        public double HostFrameLag;

        public Func<double, Pose> CodeInHAt = _ => ColocTestKit.CodeInH();
        public Func<double, bool> HostStillAt = _ => true;
        public Func<double, Vector3> JoinerError = _ => Vector3.Zero;
        public bool CodeSeen = true;
        public bool HostPublishes = true;

        readonly List<(double Deliver, HostCodeSample Sample)> _inFlight = new List<(double, HostCodeSample)>();
        double _nextSend;

        public ColocScenario(ColocalizationSettings settings = null)
        {
            Session = new ColocalizationSession(Link, Clock, Clock, settings);
        }

        /// <summary>Échantillon de l'hôte daté de <paramref name="date"/>, à l'horloge locale.</summary>
        public HostCodeSample SampleAt(double date, Pose codeInH, bool still = true, string from = FakeServerClock.Host) =>
            new HostCodeSample(codeInH, still, (ulong)Math.Round((date * 1000.0) + Clock.OffsetMs), QrSide, from);

        /// <summary>Livre un échantillon à la date <paramref name="deliver"/>.</summary>
        public void Inject(double deliver, HostCodeSample sample) => _inFlight.Add((deliver, sample));

        public void Run(int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                Now += Frame;
                double hostDate = Now - HostFrameLag;
                if (HostPublishes && Now >= _nextSend - 1e-9)
                {
                    Inject(Now + Latency, SampleAt(hostDate, CodeInHAt(hostDate), HostStillAt(hostDate)));
                    _nextSend = Now + SendInterval;
                }

                _inFlight.Sort((a, b) => a.Deliver.CompareTo(b.Deliver));
                while (_inFlight.Count > 0 && _inFlight[0].Deliver <= Now + 1e-9)
                {
                    Link.Inbox.Enqueue(_inFlight[0].Sample);
                    _inFlight.RemoveAt(0);
                }

                Pose seen = ColocTestKit.TrueJToH.ApplyInverse(CodeInHAt(Now));
                Session.Tick(Now, CodeSeen, new Pose(seen.Position + JoinerError(Now), seen.Rotation));
            }
        }

        public void RunSeconds(double seconds) => Run((int)Math.Round(seconds / Frame));

        /// <summary>Le code de l'hôte tourne autour de la verticale passant par son centre à
        /// <paramref name="degreesPerSecond"/> (téléphone tenu à bout de bras qui pivote).</summary>
        public static Func<double, Pose> Turning(float degreesPerSecond)
        {
            Pose start = ColocTestKit.CodeInH();
            Vector3 pivot = start.Position + new Vector3(0.3f, 0f, 0.4f);
            return t =>
            {
                var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(degreesPerSecond * t) * ColocTestKit.Degree);
                return new Pose(pivot + Vector3.Transform(start.Position - pivot, turn), Quaternion.Normalize(turn * start.Rotation));
            };
        }

        /// <summary>Pire écart à 5 m du code entre la transformation de la session et la vraie.</summary>
        public float ErrorAtFiveMetres() => ColocTestKit.MaxError(Session.Transform, ColocTestKit.RingAround(ColocTestKit.CodeInJ().Position, 5f), out _);
    }
}
