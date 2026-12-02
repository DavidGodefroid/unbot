package loadtest

import (
	"context"
	"os"
	"strconv"
	"strings"
	"time"
)

// loadAvgPath donne la charge moyenne de la machine (Linux). Remplaçable par les tests.
var loadAvgPath = "/proc/loadavg"

// hostLoad relève la charge moyenne sur une minute toutes les every jusqu'à l'arrêt de
// ctx, et rend la plus haute ; 0 si elle est illisible (hors Linux). Le générateur, le
// serveur et tout le reste de la machine de test y comptent : une charge supérieure au
// nombre de cœurs dit que la machine, pas seulement le serveur, était saturée.
func hostLoad(ctx context.Context, every time.Duration) float64 {
	peak := 0.0
	for {
		if data, err := os.ReadFile(loadAvgPath); err == nil {
			if fields := strings.Fields(string(data)); len(fields) > 0 {
				if value, err := strconv.ParseFloat(fields[0], 64); err == nil {
					peak = max(peak, value)
				}
			}
		}
		if !sleep(ctx, every) {
			return peak
		}
	}
}
