# Image Nakama avec le module Go d'Unbot, pour le staging et la production.
# En local, docker-compose.yml suffit (module monté depuis server/build/).
#
# Contexte de build : le dossier server/, plus le dossier balance/ en contexte nommé, car
# le module lit ses réglages au chargement et refuse de démarrer sans eux. Depuis la
# racine du dépôt :
#   docker build -f server/docker/Dockerfile --build-context balance=balance -t unbot-nakama server
# Pour n'extraire que le .so dans server/build/ :
#   docker build -f server/docker/Dockerfile --build-context balance=balance \
#     --target module --output server/build server
#
# Le module doit être compilé avec le Go et les dépendances exacts du serveur
# (docs/versions.md) : l'image pluginbuilder et l'image nakama portent le même tag,
# à monter ensemble, avec nakama-common, dans la même PR.

ARG NAKAMA_VERSION=3.42.0

FROM heroiclabs/nakama-pluginbuilder:${NAKAMA_VERSION} AS builder
WORKDIR /backend
# Dépendances d'abord, pour le cache. go.sum est facultatif tant que le module n'a
# aucune dépendance.
COPY go.mod go.su[m] ./
RUN go mod download
COPY . .
# Paquet « main » du module, relatif à server/.
ARG MODULE_PACKAGE=.
RUN go build -buildvcs=false -trimpath -buildmode=plugin -o /out/unbot.so "${MODULE_PACKAGE}"

FROM scratch AS module
COPY --from=builder /out/unbot.so /unbot.so

FROM heroiclabs/nakama:${NAKAMA_VERSION}
COPY --from=builder /out/unbot.so /nakama/data/modules/unbot.so
# Fichiers de réglage, à l'emplacement par défaut du module (UNBOT_BALANCE_DIR).
COPY --from=balance *.json /nakama/data/balance/
ENV UNBOT_BALANCE_DIR=/nakama/data/balance
