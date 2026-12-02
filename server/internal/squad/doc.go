// Package squad porte le match d'escouade autoritaire (docs/spec.md, section 5 et annexe
// D) : le serveur tient la vie des robots et des joueurs, les kills, le score, le butin, la
// mise à terre et la relève, et l'enchaînement des groupes ; le téléphone de l'hôte décide
// des déplacements des robots ; chaque téléphone juge ses propres lignes de vue.
//
// Les règles de jeu sont celles de Game.Core, portées à l'identique et lues dans les mêmes
// fichiers de balance/ : vie, à terre et relève (life.go), dégâts et munitions
// (combat.go), série et assistance (internal/score).
package squad
