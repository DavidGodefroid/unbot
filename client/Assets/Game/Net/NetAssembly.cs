namespace Game.Net
{
    /// <summary>
    /// Repère d'assembly : le client Nakama arrive avec le lot net-client.
    /// Il garantit que l'assembly existe et voit Game.Core tant qu'elle n'a pas d'autre code.
    /// </summary>
    public static class NetAssembly
    {
        public static string CoreAssemblyName => typeof(Game.Core.Contracts.WeaponId).Assembly.GetName().Name;
    }
}
