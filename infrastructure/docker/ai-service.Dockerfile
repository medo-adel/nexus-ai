# NEXUS AI — Python AI service image (Phase 2).
# Build context is ai-service/ (see docker-compose.yml).
# Dependencies come from ai-service/pyproject.toml (created in Phase 2).
# No business code is installed here beyond what pyproject.toml declares.

FROM python:3.12-slim
WORKDIR /app
ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1
COPY pyproject.toml ./
# Install the project itself (and its dependencies) from pyproject.toml.
RUN pip install --no-cache-dir .
COPY . .
EXPOSE 8000
ENTRYPOINT ["uvicorn", "app.main:app", "--host", "0.0.0.0", "--port", "8000"]
