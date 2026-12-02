// Package loadtest simule des joueurs contre un serveur Nakama qui porte le module
// d'Unbot (docs/spec.md, section 6, « Exploitation » : 1 000 joueurs simultanés). Il vit
// dans le module Go de server/ pour être vérifié par tools/check.sh server (gofmt,
// golangci-lint, go test -race, couverture) et pour relire balance/ avec le même code
// que le serveur ; il n'entre pas dans le greffon (seul le paquet racine y est compilé).
// Commande : cmd/loadtest ; procédure : README.md.
package loadtest
