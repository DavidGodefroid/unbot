using System;
using System.Collections.Generic;
using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>
    /// Valeurs de <c>MatchError.code</c> (docs/rpc.md, « Erreurs de match », ADR 0008). Un code
    /// s'ajoute par ADR : un code que ce client ne connaît pas encore se lit <see cref="Unknown"/>.
    /// </summary>
    public enum MatchErrorCode
    {
        Unknown = 0,
        InvalidMessage,
        RateLimited,
        WrongPhase,
        NotHost,
        NotAlive,
        UnknownRobot,
        RobotDestroyed,
        UnknownShot,
        DuplicateShot,
        FireRate,
        NoAmmo,
        WeaponLocked,
        ImplausibleDistance,
        UnknownPickup,
        PickupTooFar,
        PickupRefused,
        PlacementRefused,
    }

    /// <summary>Correspondance entre les codes texte de <c>MatchError</c> et <see cref="MatchErrorCode"/>.</summary>
    public static class MatchErrors
    {
        private static readonly Dictionary<string, MatchErrorCode> ByWire = new Dictionary<string, MatchErrorCode>(StringComparer.Ordinal)
        {
            ["INVALID_MESSAGE"] = MatchErrorCode.InvalidMessage,
            ["RATE_LIMITED"] = MatchErrorCode.RateLimited,
            ["WRONG_PHASE"] = MatchErrorCode.WrongPhase,
            ["NOT_HOST"] = MatchErrorCode.NotHost,
            ["NOT_ALIVE"] = MatchErrorCode.NotAlive,
            ["UNKNOWN_ROBOT"] = MatchErrorCode.UnknownRobot,
            ["ROBOT_DESTROYED"] = MatchErrorCode.RobotDestroyed,
            ["UNKNOWN_SHOT"] = MatchErrorCode.UnknownShot,
            ["DUPLICATE_SHOT"] = MatchErrorCode.DuplicateShot,
            ["FIRE_RATE"] = MatchErrorCode.FireRate,
            ["NO_AMMO"] = MatchErrorCode.NoAmmo,
            ["WEAPON_LOCKED"] = MatchErrorCode.WeaponLocked,
            ["IMPLAUSIBLE_DISTANCE"] = MatchErrorCode.ImplausibleDistance,
            ["UNKNOWN_PICKUP"] = MatchErrorCode.UnknownPickup,
            ["PICKUP_TOO_FAR"] = MatchErrorCode.PickupTooFar,
            ["PICKUP_REFUSED"] = MatchErrorCode.PickupRefused,
            ["PLACEMENT_REFUSED"] = MatchErrorCode.PlacementRefused,
        };

        private static readonly Dictionary<MatchErrorCode, string> ToWireText = Invert();

        /// <summary>Les codes texte connus, dans l'ordre de docs/rpc.md.</summary>
        public static IEnumerable<string> WireCodes => ByWire.Keys;

        /// <summary><see cref="MatchErrorCode.Unknown"/> pour un code absent, vide ou ajouté après ce client.</summary>
        public static MatchErrorCode Parse(string code) =>
            code != null && ByWire.TryGetValue(code, out MatchErrorCode value) ? value : MatchErrorCode.Unknown;

        public static MatchErrorCode CodeOf(MatchErrorMessage error) => Parse(error?.Code);

        /// <summary>Le code texte ; vide pour <see cref="MatchErrorCode.Unknown"/>.</summary>
        public static string ToWire(MatchErrorCode code) => ToWireText.TryGetValue(code, out string text) ? text : string.Empty;

        private static Dictionary<MatchErrorCode, string> Invert()
        {
            var inverse = new Dictionary<MatchErrorCode, string>();
            foreach (KeyValuePair<string, MatchErrorCode> entry in ByWire)
            {
                inverse.Add(entry.Value, entry.Key);
            }

            return inverse;
        }
    }
}
