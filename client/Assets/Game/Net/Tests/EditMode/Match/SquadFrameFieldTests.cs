using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Game.Core.Contracts;
using Game.Net.Match;
using NUnit.Framework;

namespace Game.Net.Tests.Match
{
    /// <summary>
    /// Conversions de repère de <see cref="SquadFrames"/> (ADR 0014) : chaque champ de chaque message
    /// survit, trouvé par réflexion. Un champ ajouté plus tard au contrat est rempli d'office par
    /// <see cref="Filled"/> ; s'il n'est pas recopié, ce test échoue au lieu de le perdre en silence.
    /// </summary>
    public sealed class SquadFrameFieldTests
    {
        private static readonly SquadTransform QuarterTurn = new SquadTransform((float)(Math.PI / 2), new Vector3(1, 0, 2));

        private static readonly Dictionary<string, Func<object, SquadTransform, object>> Conversions = new Dictionary<string, Func<object, SquadTransform, object>>
        {
            ["PlayerState.ToSquad"] = (m, t) => SquadFrames.ToSquad((PlayerStateMessage)m, t),
            ["PlayerState.ToLocal"] = (m, t) => SquadFrames.ToLocal((PlayerStateMessage)m, t),
            ["ShotClaim.ToSquad"] = (m, t) => SquadFrames.ToSquad((ShotClaimMessage)m, t),
            ["RobotFireIntent.ToLocal"] = (m, t) => SquadFrames.ToLocal((RobotFireIntentMessage)m, t),
            ["WaveState.ToLocal"] = (m, t) => SquadFrames.ToLocal((WaveStateMessage)m, t),
        };

        private static IEnumerable<string> Names => Conversions.Keys;

        [TestCaseSource(nameof(Names))]
        public void EveryFieldSurvivesTheIdentity(string name)
        {
            Type type = typeof(IMatchMessage).Assembly.GetType("Game.Core.Contracts." + name.Split('.')[0] + "Message", true);
            object input = Filled(type, name);
            object output = Conversions[name](input, SquadTransform.Identity);
            Assert.AreNotSame(input, output, "copie, pas le message reçu");
            AssertSame(input, output, name.Split('.')[0]);
        }

        [Test]
        public void CompactPoseFollowsTheTransformLikeTheFloatPose()
        {
            // Lacet de +90° : +Z vers +X, +X vers −Z (Compact.YawPitch). (1 ; 1,5 ; 0) → (0 ; 1,5 ; −1) + (1 ; 0 ; 2).
            var local = new PlayerStateMessage
            {
                Tick = 9, Position = new Vector3(1, 1.5f, 0), Rotation = Compact.Rotation(1000, -500), InCover = true, Seat = 2,
                PositionCm = new CompactVec3Data { XCm = 100, YCm = 150, ZCm = 0 }, YawCdeg = 1000, PitchCdeg = -500,
            };
            PlayerStateMessage squad = SquadFrames.ToSquad(local, QuarterTurn);
            Assert.AreEqual((100, 150, 100), (squad.PositionCm.XCm, squad.PositionCm.YCm, squad.PositionCm.ZCm));
            Assert.AreEqual((10000, -500), (squad.YawCdeg, squad.PitchCdeg));
            Assert.Less(Vector3.Distance(squad.Position, Compact.ToMeters(squad.PositionCm)), 0.01f, "pose flottante et compacte d'accord");
            Assert.Greater(Math.Abs(Quaternion.Dot(squad.Rotation, Compact.Rotation(squad.YawCdeg, squad.PitchCdeg))), 0.9999f);
            Assert.AreEqual((true, 2u, 9u), (squad.InCover, squad.Seat, squad.Tick));

            PlayerStateMessage back = SquadFrames.ToLocal(squad, QuarterTurn.Inverse());
            Assert.AreEqual((100, 150, 0, 1000), (back.PositionCm.XCm, back.PositionCm.YCm, back.PositionCm.ZCm, back.YawCdeg), "aller-retour");
        }

        [Test]
        public void CompactYawWrapsAndAbsentCompactPoseStaysAbsent()
        {
            var local = new PlayerStateMessage { PositionCm = new CompactVec3Data(), YawCdeg = 17000 };
            Assert.AreEqual(-10000, SquadFrames.ToSquad(local, QuarterTurn).YawCdeg, "dans ]−18000, 18000]");

            PlayerStateMessage floatOnly = SquadFrames.ToSquad(new PlayerStateMessage { Position = Vector3.UnitZ, Rotation = Quaternion.Identity, YawCdeg = 500 }, QuarterTurn);
            Assert.IsNull(floatOnly.PositionCm, "le transport compacte lui-même la pose flottante");
            Assert.AreEqual(500, floatOnly.YawCdeg, "sans pose compacte, recopié tel quel (ignoré à l'envoi)");
            Assert.Less(Vector3.Distance(new Vector3(2, 0, 2), floatOnly.Position), 1e-5f);
        }

        [Test]
        public void NullMessagesAreRefused()
        {
            Assert.Throws<ArgumentNullException>(() => SquadFrames.ToSquad((PlayerStateMessage)null, QuarterTurn));
            Assert.Throws<ArgumentNullException>(() => SquadFrames.ToLocal((PlayerStateMessage)null, QuarterTurn));
        }

        /// <summary>Instance dont chaque propriété modifiable a une valeur non nulle ; un type inconnu fait échouer.</summary>
        private static object Filled(Type type, string path)
        {
            object o = Activator.CreateInstance(type);
            foreach (PropertyInfo p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite))
            {
                p.SetValue(o, Value(p.PropertyType, path + "." + p.Name));
            }

            return o;
        }

        private static object Value(Type type, string path)
        {
            Type t = Nullable.GetUnderlyingType(type) ?? type;
            if (t.IsEnum)
            {
                return Enum.GetValues(t).Cast<object>().Last();
            }

            switch (Type.GetTypeCode(t))
            {
                case TypeCode.Boolean: return true;
                case TypeCode.UInt32: return 7u;
                case TypeCode.Int32: return 1234;
                case TypeCode.UInt64: return 9UL;
                case TypeCode.Int64: return 9L;
                case TypeCode.Single: return 0.5f;
                case TypeCode.String: return path;
            }

            if (t == typeof(Vector3))
            {
                return new Vector3(1.25f, -0.5f, 3f);
            }

            if (t == typeof(Quaternion))
            {
                return Quaternion.Normalize(new Quaternion(0.1f, 0.7f, 0.1f, 0.7f));
            }

            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            {
                Type item = t.GetGenericArguments()[0];
                Array array = Array.CreateInstance(item, 1);
                array.SetValue(Value(item, path + "[0]"), 0);
                return array;
            }

            if (t.IsClass && t.Namespace == typeof(IMatchMessage).Namespace)
            {
                return Filled(t, path);
            }

            Assert.Fail($"{path} : type {t} non géré, à ajouter à ce test");
            return null;
        }

        private static void AssertSame(object expected, object actual, string path)
        {
            switch (expected)
            {
                case null:
                    Assert.IsNull(actual, path);
                    return;
                case float f:
                    Assert.AreEqual(f, (float)actual, 1e-5f, path);
                    return;
                case Vector3 v:
                    Assert.Less(Vector3.Distance(v, (Vector3)actual), 1e-5f, path);
                    return;
                case Quaternion q:
                    Assert.Greater(Math.Abs(Quaternion.Dot(q, (Quaternion)actual)), 0.99999f, path);
                    return;
                case string _:
                    Assert.AreEqual(expected, actual, path);
                    return;
                case IEnumerable list:
                    object[] a = list.Cast<object>().ToArray(), b = ((IEnumerable)actual).Cast<object>().ToArray();
                    Assert.AreEqual(a.Length, b.Length, path);
                    for (int i = 0; i < a.Length; i++)
                    {
                        AssertSame(a[i], b[i], $"{path}[{i}]");
                    }

                    return;
            }

            Type type = expected.GetType();
            if (!type.IsClass)
            {
                Assert.AreEqual(expected, actual, path);
                return;
            }

            foreach (PropertyInfo p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                AssertSame(p.GetValue(expected), p.GetValue(actual), path + "." + p.Name);
            }
        }
    }
}
