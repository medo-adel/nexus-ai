# NEXUS AI — Angular frontend image (Phase 2).
# DEV IMAGE ONLY for Phase 2: it runs the Angular dev server (ng serve).
# There is NO production build / nginx stage here — that arrives with the
# production deployment phase. Do not use this image for production.
# Build context is frontend/ (see docker-compose.yml).

FROM node:24-alpine
WORKDIR /app
# package-lock.json does not exist yet in Phase 2 (npm install has not
# been run on the target device); package*.json copies it when present.
COPY package*.json ./
RUN npm install
COPY . .
EXPOSE 4200
# ng serve on 0.0.0.0 so the port mapping (127.0.0.1:4200) works.
CMD ["npm", "start"]
