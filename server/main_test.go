package main

import "testing"

func TestBanner(t *testing.T) {
	if got := banner("  "); got != "module unbot chargé" {
		t.Fatalf("banner vide : %q", got)
	}
	if got := banner("x"); got != "module x chargé" {
		t.Fatalf("banner : %q", got)
	}
}
