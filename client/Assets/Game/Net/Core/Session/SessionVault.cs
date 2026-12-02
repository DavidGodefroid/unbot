using System;

namespace Game.Net
{
    /// <summary>
    /// Jetons de session gardés sur l'appareil, EN CLAIR, dans le <see cref="IKeyValueStore"/>
    /// (PlayerPrefs dans Unity ; passage au Keychain et au Keystore : décision ultérieure).
    /// Les deux jetons tiennent sous une seule clé et une valeur déjà écrite n'est pas réécrite :
    /// un rafraîchissement de session coûte une écriture, donc un seul <c>PlayerPrefs.Save()</c>,
    /// même si le SDK annonce la même session deux fois.
    /// </summary>
    public sealed class SessionVault
    {
        public const string StoreKey = "unbot.session";

        /// <summary>Un jeton Nakama est un JWT : il ne contient jamais de saut de ligne.</summary>
        private const char Separator = '\n';

        private readonly IKeyValueStore _store;
        private string _stored;
        private bool _read;

        public SessionVault(IKeyValueStore store)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
        }

        /// <summary>Garde les deux jetons. Rend faux, sans rien écrire, s'ils sont déjà gardés tels quels.</summary>
        public bool Save(string authToken, string refreshToken)
        {
            refreshToken = refreshToken ?? string.Empty;
            if (string.IsNullOrEmpty(authToken) || authToken.Contains(Separator) || refreshToken.Contains(Separator))
            {
                throw new ArgumentException("Jeton de session vide ou mal formé.", nameof(authToken));
            }

            string packed = authToken + Separator + refreshToken;
            if (packed == Stored())
            {
                return false;
            }

            _store.Write(StoreKey, packed);
            _stored = packed;
            return true;
        }

        /// <summary>Jetons gardés ; faux s'il n'y en a pas ou si la valeur est abîmée. Le jeton de
        /// rafraîchissement peut être vide.</summary>
        public bool TryLoad(out string authToken, out string refreshToken)
        {
            string packed = Stored();
            int cut = packed == null ? -1 : packed.IndexOf(Separator);
            bool valid = cut > 0 && packed.IndexOf(Separator, cut + 1) < 0;
            authToken = valid ? packed.Substring(0, cut) : null;
            refreshToken = valid ? packed.Substring(cut + 1) : null;
            return valid;
        }

        /// <summary>Oublie la session. N'écrit rien s'il n'y en avait pas.</summary>
        public void Clear()
        {
            if (Stored() != null)
            {
                _store.Remove(StoreKey);
                _stored = null;
            }
        }

        private string Stored()
        {
            if (!_read)
            {
                _stored = _store.Read(StoreKey);
                _read = true;
            }

            return _stored;
        }
    }
}
