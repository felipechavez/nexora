# Imagen del cliente web + Caddy. Contexto de compilación: la raíz del repositorio (ver docker-compose.prod.yml).
# El .dockerignore asociado (caddy.Dockerfile.dockerignore) deja pasar solo web/ e infra/Caddyfile.
FROM node:22-alpine@sha256:4e5e4d771c83a7427bf92fa7706b43a3bb0e0374ff2583319a4af2e46e05e694 AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

# Caddy con el módulo layer4 (imagen oficial de LiveKit para este fin), fijada por digest.
FROM livekit/caddyl4@sha256:9dd090159a6042a907dbff0ce9dda27a21d2a559dc7b03b60a8e6b1b60b8348e
COPY --from=web /web/dist /srv/web
COPY infra/Caddyfile /etc/caddy/Caddyfile
# Certificados y configuración persistentes: se montan como volúmenes en /data y /config.
ENV XDG_DATA_HOME=/data XDG_CONFIG_HOME=/config
CMD ["run", "--config", "/etc/caddy/Caddyfile", "--adapter", "caddyfile"]
