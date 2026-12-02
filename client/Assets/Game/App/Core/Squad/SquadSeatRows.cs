using System;
using System.Collections.Generic;
using Game.Presentation;

namespace Game.App
{
    /// <summary>Les sièges de l'écran Escouade, d'après le transport (joueur, hôte, connexion) et
    /// l'état du match (pseudonyme de <c>SquadRoster</c>, ADR 0015).</summary>
    public static class SquadSeatRows
    {
        /// <summary>Remplit <paramref name="rows"/> (vidée d'abord) ; <paramref name="state"/> peut être nul
        /// avant la session (aucun pseudonyme alors).</summary>
        public static List<SquadSeatRow> Build(ISquadMatch match, SquadMatchState state, List<SquadSeatRow> rows)
        {
            _ = rows ?? throw new ArgumentNullException(nameof(rows));
            rows.Clear();
            for (uint seat = 1; match != null && seat <= SquadSession.MaxSeats; seat++)
            {
                string user = match.UserOfSeat(seat);
                if (user.Length > 0)
                {
                    string name = state?.NameOf(seat) ?? string.Empty;
                    rows.Add(new SquadSeatRow(seat, user == match.LocalUserId, user == match.HostUserId, match.IsSeatConnected(seat), name));
                }
            }

            return rows;
        }
    }
}
