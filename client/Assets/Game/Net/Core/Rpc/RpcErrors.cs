using System;
using System.Globalization;
using Game.Core.Contracts;
using Game.Net.Json;

namespace Game.Net
{
    /// <summary>Version du contrat des RPC, « MAJEUR.MINEUR » (docs/rpc.md).</summary>
    public static class ApiVersion
    {
        /// <summary>Version parlée par ce client, envoyée dans chaque entrée.</summary>
        public const string Current = "1.0";

        /// <summary>Majeur d'une version faite de deux entiers décimaux ; faux si elle est mal formée.</summary>
        public static bool TryParseMajor(string version, out int major)
        {
            major = 0;
            int dot = version == null ? -1 : version.IndexOf('.');
            return dot > 0
                && int.TryParse(version.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out major)
                && int.TryParse(version.AsSpan(dot + 1), NumberStyles.None, CultureInfo.InvariantCulture, out _);
        }

        /// <summary>Vrai si le serveur parle le même majeur que <paramref name="client"/>.</summary>
        public static bool IsCompatible(string server, string client = Current)
        {
            return TryParseMajor(server, out int serverMajor) && TryParseMajor(client, out int clientMajor) && serverMajor == clientMajor;
        }
    }

    /// <summary>Erreurs du contrat : corps <c>{ "error": { "code", "message" } }</c> vers <see cref="BackendErrorCode"/>.</summary>
    public static class RpcErrors
    {
        /// <summary>Code du tableau de docs/rpc.md, sensible à la casse ; tout autre code donne <see cref="BackendErrorCode.Unknown"/>.</summary>
        public static BackendErrorCode FromCode(string code)
        {
            switch (code)
            {
                case "UNAUTHENTICATED":
                    return BackendErrorCode.Unauthenticated;
                case "INVALID_ARGUMENT":
                    return BackendErrorCode.InvalidArgument;
                case "NOT_FOUND":
                    return BackendErrorCode.NotFound;
                case "ALREADY_COMPLETED":
                    return BackendErrorCode.AlreadyCompleted;
                case "EXPIRED":
                    return BackendErrorCode.Expired;
                case "RATE_LIMITED":
                    return BackendErrorCode.RateLimited;
                case "IMPLAUSIBLE":
                    return BackendErrorCode.Implausible;
                case "VERSION_MISMATCH":
                    return BackendErrorCode.VersionMismatch;
                case "SQUAD_FULL":
                    return BackendErrorCode.SquadFull;
                default:
                    return BackendErrorCode.Unknown;
            }
        }

        /// <summary>
        /// Vrai si le corps porte un champ <c>error</c>. Un objet d'erreur mal formé (pas un objet,
        /// code absent ou non textuel) reste une erreur : <see cref="BackendErrorCode.Unknown"/>.
        /// </summary>
        public static bool TryRead(JsonValue body, out BackendErrorCode code, out string message)
        {
            code = BackendErrorCode.None;
            message = null;
            if (body.Kind != JsonKind.Map || !body.TryGet("error", out JsonValue error))
            {
                return false;
            }

            code = BackendErrorCode.Unknown;
            if (error.Kind == JsonKind.Map)
            {
                if (error.TryGet("code", out JsonValue raw) && raw.Kind == JsonKind.Text)
                {
                    code = FromCode(raw.AsString());
                    message = raw.AsString();
                }

                if (error.TryGet("message", out JsonValue text) && text.Kind == JsonKind.Text)
                {
                    message = message == null ? text.AsString() : message + " : " + text.AsString();
                }
            }

            return true;
        }
    }
}
