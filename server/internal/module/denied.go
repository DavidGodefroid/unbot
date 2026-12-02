package module

import (
	"fmt"
	"reflect"

	"github.com/heroiclabs/nakama-common/runtime"
)

// errDisabled est le message d'un appel à une API standard de Nakama que le jeu n'utilise
// pas : HTTP 403 (PermissionDenied), ou erreur de socket sans fermer la connexion.
const errDisabled = "API_DISABLED"

// codePermissionDenied est le code gRPC « PermissionDenied » (HTTP 403).
const codePermissionDenied = 7

// deniedAPIs sont les API HTTP (et gRPC) standard de Nakama 3.42.0 fermées aux clients
// (issue #276), par le nom de leur hook « avant » (RegisterBefore<nom>). Le client du jeu
// (client/Assets/Game/Net/) n'appelle que : connexion par appareil, rafraîchissement de
// session, RPC, lecture, mise à jour et suppression du compte, liaison Apple et Google ;
// la connexion Apple ou Google (retrouver sa progression sur un autre téléphone,
// section 6), la liaison d'un appareil et la déliaison restent ouvertes (docs/rpc.md,
// « API standard de Nakama »). Sont fermés :
//
//   - utilisateurs (GET /v2/user) : nom, pseudonyme, langue, métadonnées, dates, présence
//     et identifiants Apple ou Google de n'importe quel joueur ;
//   - amis et groupes : listes de joueurs, présence, invitations ;
//   - classements et tournois : lignes avec nom d'utilisateur et dates d'écriture,
//     écriture directe d'un score. Les classements passent par rpc_get_leaderboard ;
//   - liste des matchs, matchmaker, groupes de jeu (parties), messages de canaux,
//     notifications : le jeu n'a que ses matchs d'escouade, rejoints par jeton ;
//   - connexions et liaisons par d'autres moyens (adresse électronique et mot de passe,
//     identifiant libre, Facebook, Game Center, Steam, fournisseur générique) : elles
//     enregistreraient des données que la section 7 exclut, hors des hooks du compte
//     (pseudonyme, adresse) ;
//   - achats et abonnements : aucun en v1 ;
//   - stockage, en lecture, liste, écriture et suppression (ADR 0013) : un client modifié
//     y poserait des objets publics, lus par d'autres joueurs. Le profil est écrit par le
//     serveur seul (nk.StorageWrite, qui ne passe pas par ces hooks).
var deniedAPIs = []string{
	"GetUsers",
	"ListFriends", "ListFriendsOfFriends", "AddFriends", "DeleteFriends", "BlockFriends", "ImportFacebookFriends", "ImportSteamFriends",
	"CreateGroup", "UpdateGroup", "DeleteGroup", "JoinGroup", "LeaveGroup", "AddGroupUsers", "BanGroupUsers", "KickGroupUsers",
	"PromoteGroupUsers", "DemoteGroupUsers", "ListGroupUsers", "ListUserGroups", "ListGroups",
	"ListLeaderboardRecords", "ListLeaderboardRecordsAroundOwner", "WriteLeaderboardRecord", "DeleteLeaderboardRecord",
	"ListTournaments", "JoinTournament", "ListTournamentRecords", "ListTournamentRecordsAroundOwner", "WriteTournamentRecord", "DeleteTournamentRecord",
	"ListMatches", "GetMatchmakerStats", "ListParties", "ListChannelMessages", "ListNotifications", "DeleteNotifications",
	"Authenticate", "AuthenticateCustom", "AuthenticateEmail", "AuthenticateFacebook", "AuthenticateFacebookInstantGame", "AuthenticateGameCenter", "AuthenticateSteam",
	"Link", "LinkCustom", "LinkEmail", "LinkFacebook", "LinkFacebookInstantGame", "LinkGameCenter", "LinkSteam",
	"Unlink", "UnlinkCustom", "UnlinkEmail", "UnlinkFacebook", "UnlinkFacebookInstantGame", "UnlinkGameCenter", "UnlinkSteam",
	"ValidatePurchase", "ValidatePurchaseApple", "ValidatePurchaseGoogle", "ValidatePurchaseHuawei", "ValidatePurchaseFacebookInstant", "ValidatePurchaseSamsung",
	"ValidateSubscription", "ValidateSubscriptionApple", "ValidateSubscriptionGoogle", "ListSubscriptions", "GetSubscription",
	"ReadStorageObjects", "ListStorageObjects", "WriteStorageObjects", "DeleteStorageObjects",
}

// deniedRt sont les messages de socket fermés : canaux de discussion, matchs relayés,
// matchmaker, groupes de jeu et statuts (suivre un joueur rend sa présence). Le jeu
// n'utilise que l'entrée dans un match, ses données et sa sortie (et ping, pong).
var deniedRt = []string{
	"ChannelJoin", "ChannelLeave", "ChannelMessageSend", "ChannelMessageUpdate", "ChannelMessageRemove",
	"MatchCreate", "MatchmakerAdd", "MatchmakerRemove",
	"PartyCreate", "PartyJoin", "PartyLeave", "PartyPromote", "PartyAccept", "PartyRemove", "PartyClose",
	"PartyJoinRequestList", "PartyMatchmakerAdd", "PartyMatchmakerRemove", "PartyDataSend", "PartyUpdate",
	"StatusFollow", "StatusUnfollow", "StatusUpdate",
}

// RegisterDenied ferme sur l'initialiseur de Nakama les API standard dont le jeu n'a pas
// besoin (deniedAPIs, deniedRt). Un message de socket refusé vaut une erreur au client
// sans fermer sa connexion : son match continue. Appelé par InitModule (main.go) après
// Init : les tests unitaires d'Init n'ont pas d'initialiseur complet.
func RegisterDenied(initializer runtime.Initializer) error {
	if err := registerDenied(initializer, deniedAPIs, deniedRt); err != nil {
		return fmt.Errorf("module: API standard fermées : %w", err)
	}
	return nil
}

// registerDenied enregistre un hook qui refuse chaque API et chaque message nommés.
//
// Les soixante-dix méthodes RegisterBefore<nom> de runtime.Initializer ont chacune leur
// type de requête : elles sont appelées par réflexion, avec un hook du type attendu qui
// rend une requête nulle et l'erreur API_DISABLED. Une méthode absente (Nakama monté de
// version) empêche le module de se charger.
func registerDenied(hooks any, apis, rt []string) error {
	target := reflect.ValueOf(hooks)
	for _, name := range apis {
		method := target.MethodByName("RegisterBefore" + name)
		if !method.IsValid() || method.Type().NumIn() != 1 {
			return fmt.Errorf("RegisterBefore%s : hook absent", name)
		}
		if err := register(method, method.Type().In(0)); err != nil {
			return fmt.Errorf("RegisterBefore%s : %w", name, err)
		}
	}
	method := target.MethodByName("RegisterBeforeRt")
	if !method.IsValid() || method.Type().NumIn() != 2 {
		return fmt.Errorf("RegisterBeforeRt : hook absent")
	}
	for _, id := range rt {
		if err := register(method, method.Type().In(1), reflect.ValueOf(id)); err != nil {
			return fmt.Errorf("RegisterBeforeRt(%s) : %w", id, err)
		}
	}
	return nil
}

var errorType = reflect.TypeFor[error]()

// register appelle method(first..., hook) avec un hook de type hookType qui refuse
// l'appel, et rend l'erreur de l'enregistrement.
func register(method reflect.Value, hookType reflect.Type, first ...reflect.Value) error {
	if hookType.Kind() != reflect.Func || hookType.NumOut() == 0 || hookType.Out(hookType.NumOut()-1) != errorType {
		return fmt.Errorf("type de hook inattendu %v", hookType)
	}
	hook := reflect.MakeFunc(hookType, func([]reflect.Value) []reflect.Value {
		out := make([]reflect.Value, hookType.NumOut())
		for i := range out {
			out[i] = reflect.Zero(hookType.Out(i))
		}
		var err error = runtime.NewError(errDisabled, codePermissionDenied)
		out[len(out)-1] = reflect.ValueOf(&err).Elem()
		return out
	})
	out := method.Call(append(first, hook))
	if err, _ := out[0].Interface().(error); err != nil {
		return err
	}
	return nil
}
