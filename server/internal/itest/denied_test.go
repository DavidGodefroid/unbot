//go:build integration

package itest

import (
	"encoding/base64"
	"net/http"
	"strings"
	"testing"

	"github.com/heroiclabs/nakama-common/rtapi"
)

// Issue #276 : les API standard de Nakama dont le jeu n'a pas besoin sont fermées, une
// par une (server/internal/module/denied.go, deniedAPIs) : 403 et API_DISABLED, sans rien
// rendre ni écrire. Les chemins sont ceux de apigrpc.swagger.json de Nakama 3.42.0.
func TestStandardAPIsDeniedEndToEnd(t *testing.T) {
	session, other := login(t, "api-fermees"), login(t, "api-fermees-autre")
	basic := "Basic " + base64.StdEncoding.EncodeToString([]byte(serverKey+":"))
	const group = "00000000-0000-4000-8000-000000000276"
	routes := []struct{ name, method, path string }{
		{"GetUsers", http.MethodGet, "/v2/user?ids=" + other.UserID},
		{"ListFriends", http.MethodGet, "/v2/friend"},
		{"ListFriendsOfFriends", http.MethodGet, "/v2/friend/friends"},
		{"AddFriends", http.MethodPost, "/v2/friend?ids=" + other.UserID},
		{"DeleteFriends", http.MethodDelete, "/v2/friend?ids=" + other.UserID},
		{"BlockFriends", http.MethodPost, "/v2/friend/block?ids=" + other.UserID},
		{"ImportFacebookFriends", http.MethodPost, "/v2/friend/facebook"},
		{"ImportSteamFriends", http.MethodPost, "/v2/friend/steam"},
		{"CreateGroup", http.MethodPost, "/v2/group"},
		{"UpdateGroup", http.MethodPut, "/v2/group/" + group},
		{"DeleteGroup", http.MethodDelete, "/v2/group/" + group},
		{"JoinGroup", http.MethodPost, "/v2/group/" + group + "/join"},
		{"LeaveGroup", http.MethodPost, "/v2/group/" + group + "/leave"},
		{"AddGroupUsers", http.MethodPost, "/v2/group/" + group + "/add"},
		{"BanGroupUsers", http.MethodPost, "/v2/group/" + group + "/ban"},
		{"KickGroupUsers", http.MethodPost, "/v2/group/" + group + "/kick"},
		{"PromoteGroupUsers", http.MethodPost, "/v2/group/" + group + "/promote"},
		{"DemoteGroupUsers", http.MethodPost, "/v2/group/" + group + "/demote"},
		{"ListGroupUsers", http.MethodGet, "/v2/group/" + group + "/user"},
		{"ListUserGroups", http.MethodGet, "/v2/user/" + other.UserID + "/group"},
		{"ListGroups", http.MethodGet, "/v2/group"},
		{"ListLeaderboardRecords", http.MethodGet, "/v2/leaderboard/weekly"},
		{"ListLeaderboardRecordsAroundOwner", http.MethodGet, "/v2/leaderboard/weekly/owner/" + other.UserID},
		{"WriteLeaderboardRecord", http.MethodPost, "/v2/leaderboard/weekly"},
		{"DeleteLeaderboardRecord", http.MethodDelete, "/v2/leaderboard/weekly"},
		{"ListTournaments", http.MethodGet, "/v2/tournament"},
		{"JoinTournament", http.MethodPost, "/v2/tournament/t/join"},
		{"ListTournamentRecords", http.MethodGet, "/v2/tournament/t"},
		{"ListTournamentRecordsAroundOwner", http.MethodGet, "/v2/tournament/t/owner/" + other.UserID},
		{"WriteTournamentRecord", http.MethodPut, "/v2/tournament/t"},
		{"DeleteTournamentRecord", http.MethodDelete, "/v2/tournament/t"},
		{"ListMatches", http.MethodGet, "/v2/match"},
		{"GetMatchmakerStats", http.MethodGet, "/v2/matchmaker/stats"},
		{"ListParties", http.MethodGet, "/v2/party"},
		{"ListChannelMessages", http.MethodGet, "/v2/channel/canal"},
		{"ListNotifications", http.MethodGet, "/v2/notification"},
		{"DeleteNotifications", http.MethodDelete, "/v2/notification?ids=n"},
		{"Authenticate", http.MethodPost, "/v2/account/authenticate"},
		{"AuthenticateCustom", http.MethodPost, "/v2/account/authenticate/custom?create=true"},
		{"AuthenticateEmail", http.MethodPost, "/v2/account/authenticate/email?create=true"},
		{"AuthenticateFacebook", http.MethodPost, "/v2/account/authenticate/facebook"},
		{"AuthenticateFacebookInstantGame", http.MethodPost, "/v2/account/authenticate/facebookinstantgame"},
		{"AuthenticateGameCenter", http.MethodPost, "/v2/account/authenticate/gamecenter"},
		{"AuthenticateSteam", http.MethodPost, "/v2/account/authenticate/steam"},
		{"Link", http.MethodPost, "/v2/account/link"},
		{"LinkCustom", http.MethodPost, "/v2/account/link/custom"},
		{"LinkEmail", http.MethodPost, "/v2/account/link/email"},
		{"LinkFacebook", http.MethodPost, "/v2/account/link/facebook"},
		{"LinkFacebookInstantGame", http.MethodPost, "/v2/account/link/facebookinstantgame"},
		{"LinkGameCenter", http.MethodPost, "/v2/account/link/gamecenter"},
		{"LinkSteam", http.MethodPost, "/v2/account/link/steam"},
		{"Unlink", http.MethodPost, "/v2/account/unlink"},
		{"UnlinkCustom", http.MethodPost, "/v2/account/unlink/custom"},
		{"UnlinkEmail", http.MethodPost, "/v2/account/unlink/email"},
		{"UnlinkFacebook", http.MethodPost, "/v2/account/unlink/facebook"},
		{"UnlinkFacebookInstantGame", http.MethodPost, "/v2/account/unlink/facebookinstantgame"},
		{"UnlinkGameCenter", http.MethodPost, "/v2/account/unlink/gamecenter"},
		{"UnlinkSteam", http.MethodPost, "/v2/account/unlink/steam"},
		{"ValidatePurchase", http.MethodPost, "/v2/iap/purchase/autre"},
		{"ValidatePurchaseApple", http.MethodPost, "/v2/iap/purchase/apple"},
		{"ValidatePurchaseGoogle", http.MethodPost, "/v2/iap/purchase/google"},
		{"ValidatePurchaseHuawei", http.MethodPost, "/v2/iap/purchase/huawei"},
		{"ValidatePurchaseFacebookInstant", http.MethodPost, "/v2/iap/purchase/facebookinstant"},
		{"ValidatePurchaseSamsung", http.MethodPost, "/v2/iap/purchase/samsung"},
		{"ValidateSubscription", http.MethodPost, "/v2/iap/subscription/autre"},
		{"ValidateSubscriptionApple", http.MethodPost, "/v2/iap/subscription/apple"},
		{"ValidateSubscriptionGoogle", http.MethodPost, "/v2/iap/subscription/google"},
		{"ListSubscriptions", http.MethodPost, "/v2/iap/subscription"},
		{"GetSubscription", http.MethodGet, "/v2/iap/subscription/produit"},
		// ADR 0013 : le stockage, entre joueurs comme pour soi.
		{"ReadStorageObjects", http.MethodPost, "/v2/storage"},
		{"ListStorageObjects", http.MethodGet, "/v2/storage/notes?user_id=" + other.UserID},
		{"WriteStorageObjects", http.MethodPut, "/v2/storage"},
		{"DeleteStorageObjects", http.MethodPut, "/v2/storage/delete"},
	}
	for _, route := range routes {
		auth := session.bearer
		if strings.HasPrefix(route.path, "/v2/account/authenticate") {
			auth = basic
		}
		var body any
		if route.method != http.MethodGet && route.method != http.MethodDelete {
			body = map[string]any{}
		}
		status, data, err := nakama.Do(route.method, route.path, auth, body)
		if err != nil || status != http.StatusForbidden || !strings.Contains(string(data), "API_DISABLED") || strings.Contains(string(data), other.Username) {
			t.Errorf("%s (%s %s) : statut %d, %v, %s ; attendu 403 API_DISABLED", route.name, route.method, route.path, status, err, data)
		}
	}
	// Rien n'a été écrit : ni ami, ni groupe, ni objet de stockage.
	if rows := sqlExec(t, `SELECT (SELECT count(*) FROM user_edge WHERE source_id = '`+session.UserID+`') + (SELECT count(*) FROM groups)
		+ (SELECT count(*) FROM storage WHERE user_id = '`+session.UserID+`')`); rows != "0" {
		t.Errorf("%s ligne(s) d'amis, de groupes ou de stockage écrites", rows)
	}
	// Ce que le jeu utilise reste ouvert.
	if status, data, err := nakama.Do(http.MethodGet, "/v2/account", session.bearer, nil); err != nil || status != http.StatusOK {
		t.Errorf("GET /v2/account : statut %d, %v, %s", status, err, data)
	}
}

// Issue #276 : les messages de socket dont le jeu n'a pas besoin sont refusés, sans fermer
// la connexion : le joueur rejoint ensuite son escouade sur le même socket.
func TestRealtimeMessagesDeniedEndToEnd(t *testing.T) {
	session, other := login(t, "socket-ferme"), login(t, "socket-ferme-autre")
	rt, err := nakama.Connect(session)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(rt.Close)
	for label, envelope := range map[string]*rtapi.Envelope{
		"ChannelJoin":        {Message: &rtapi.Envelope_ChannelJoin{ChannelJoin: &rtapi.ChannelJoin{Target: other.UserID, Type: 2}}},
		"StatusFollow":       {Message: &rtapi.Envelope_StatusFollow{StatusFollow: &rtapi.StatusFollow{UserIds: []string{other.UserID}}}},
		"MatchCreate":        {Message: &rtapi.Envelope_MatchCreate{MatchCreate: &rtapi.MatchCreate{}}},
		"MatchmakerAdd":      {Message: &rtapi.Envelope_MatchmakerAdd{MatchmakerAdd: &rtapi.MatchmakerAdd{MinCount: 2, MaxCount: 2, Query: "*"}}},
		"PartyCreate":        {Message: &rtapi.Envelope_PartyCreate{PartyCreate: &rtapi.PartyCreate{MaxSize: 4}}},
		"ChannelMessageSend": {Message: &rtapi.Envelope_ChannelMessageSend{ChannelMessageSend: &rtapi.ChannelMessageSend{ChannelId: "canal", Content: "{}"}}},
	} {
		reply, err := rt.Request(envelope)
		if err == nil || err.Error() != "API_DISABLED" || rt.Closed() {
			t.Errorf("%s : %v, %v (socket fermé : %v)", label, reply, err, rt.Closed())
		}
	}
	created := call(t, session, "rpc_create_squad", `{"cell":"`+sampleCell+`"}`)
	if err := rt.Join(created["match_id"].(string)); err != nil || rt.Closed() {
		t.Errorf("entrée dans l'escouade après les refus : %v", err)
	}
}
