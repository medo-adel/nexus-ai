# NEXUS AI — production frontend image (Phase 8).
# Multi-stage: Node builds the Angular app, nginx serves the static
# output. The dev image (frontend.Dockerfile) runs `ng serve` and must
# NEVER be used for production.
# Build context is the REPO ROOT (see docker-compose.prod.yml), so the
# nginx config can be copied from infrastructure/docker/.
FROM node:24-alpine AS build
WORKDIR /app
COPY frontend/package*.json ./
RUN npm ci --no-audit --no-fund
COPY frontend/ ./
RUN npm run build
# Fail loudly if Angular's output layout changes (the nginx stage below
# would otherwise serve an empty directory).
RUN test -f /app/dist/nexus-portal/browser/index.html

FROM nginx:1.27-alpine
COPY --from=build /app/dist/nexus-portal/browser /usr/share/nginx/html
COPY infrastructure/docker/nginx.conf /etc/nginx/conf.d/default.conf
EXPOSE 80
CMD ["nginx", "-g", "daemon off;"]
