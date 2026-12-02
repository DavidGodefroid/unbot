using System;

namespace Game.Net
{
    /// <summary>Petit stockage local de chaînes (PlayerPrefs dans Unity, un dictionnaire dans les tests).</summary>
    public interface IKeyValueStore
    {
        /// <summary>Valeur de la clé, ou <c>null</c> si elle est absente.</summary>
        string Read(string key);

        void Write(string key, string value);

        void Remove(string key);
    }

    /// <summary>
    /// Identifiant d'appareil de la connexion anonyme (section 6, « Comptes ») : un UUID aléatoire
    /// créé au premier lancement et gardé sur l'appareil. Ce n'est ni un identifiant matériel ni un
    /// identifiant publicitaire, et il ne dit rien du téléphone. Nakama exige de 10 à 128 octets
    /// sans espace ni caractère de contrôle (<c>server/api_authenticate.go</c>, v3.42.0).
    /// Le perdre (désinstallation, stockage effacé), c'est perdre le compte s'il n'est pas lié.
    /// </summary>
    public static class DeviceIdentity
    {
        public const string StoreKey = "unbot.device_id";

        public const int MinLength = 10;

        public const int MaxLength = 128;

        public static string GetOrCreate(IKeyValueStore store)
        {
            if (store == null)
            {
                throw new ArgumentNullException(nameof(store));
            }

            string id = store.Read(StoreKey);
            if (!IsValid(id))
            {
                id = Guid.NewGuid().ToString("D");
                store.Write(StoreKey, id);
            }

            return id;
        }

        /// <summary>Oublie l'identifiant, après la suppression du compte : le prochain lancement en crée un autre.</summary>
        public static void Forget(IKeyValueStore store)
        {
            (store ?? throw new ArgumentNullException(nameof(store))).Remove(StoreKey);
        }

        /// <summary>Vrai pour 10 à 128 caractères parmi les lettres ASCII, les chiffres, « - » et « _ ».</summary>
        public static bool IsValid(string id)
        {
            if (id == null || id.Length < MinLength || id.Length > MaxLength)
            {
                return false;
            }

            foreach (char c in id)
            {
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_'))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
