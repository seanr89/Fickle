.DEFAULT_GOAL := help

COMPOSE ?= docker compose
ASPNETCORE_ENVIRONMENT ?= Development
API_PROJECT ?= src/FlagService.Api
WEB_DIR ?= src/web
SDK_TS_DIR ?= src/sdk-ts
UNIT_TEST_PROJECT ?= tests/FlagService.UnitTests
API_URL ?= http://localhost:5000
WEB_URL ?= http://localhost:5173
DOCKER_APP_URL ?= http://localhost:8080

.PHONY: help up down logs restart \
	db-up db-down db-migrate \
	web-install api web dev \
	build build-web build-sdk-ts build-dotnet \
	test test-unit test-dotnet test-web test-sdk-ts \
	multi-replica-up multi-replica-down

help: ## Show available targets with descriptions
	@awk 'BEGIN {FS = ":.*## "} /^[a-zA-Z0-9_-]+:.*## / {printf "  %-20s %s\n", $$1, $$2}' $(MAKEFILE_LIST)

# --- Full-stack Docker ---

up: ## Build and start PostgreSQL, API, and compiled Admin UI via Docker Compose
	$(COMPOSE) up -d --build
	@echo "Fickle is running at $(DOCKER_APP_URL)"

down: ## Stop and remove Docker Compose containers
	$(COMPOSE) down

logs: ## Tail Docker Compose service logs
	$(COMPOSE) logs -f

restart: ## Restart Docker Compose services
	$(COMPOSE) restart

# --- Database ---

db-up: ## Start PostgreSQL 17 and wait until healthy
	$(COMPOSE) up -d --wait postgres

db-down: ## Stop PostgreSQL 17 (preserves data volume)
	$(COMPOSE) stop postgres

db-migrate: ## Restore dotnet-ef tool and apply EF Core migrations
	dotnet tool restore
	dotnet tool run dotnet-ef -- database update --project $(API_PROJECT)

# --- Local source development ---

web-install: ## Install Admin SPA npm dependencies if missing
	@if [ ! -d "$(WEB_DIR)/node_modules" ]; then \
		cd "$(WEB_DIR)" && npm ci; \
	fi

api: ## Run the .NET 10 API locally (http://localhost:5000)
	ASPNETCORE_ENVIRONMENT=$(ASPNETCORE_ENVIRONMENT) ASPNETCORE_URLS=$(API_URL) dotnet run --project $(API_PROJECT)

web: web-install ## Run the Vite Admin SPA dev server locally (http://localhost:5173)
	cd $(WEB_DIR) && npm run dev

dev: db-up db-migrate web-install ## Start DB, run migrations, and run API + Admin SPA locally
	@set -eu; \
	API_PID=""; \
	WEB_PID=""; \
	cleanup() { \
		trap - INT TERM EXIT; \
		for pid in $$API_PID $$WEB_PID; do \
			if [ -n "$$pid" ]; then \
				pkill -TERM -P "$$pid" 2>/dev/null || true; \
				kill -TERM "$$pid" 2>/dev/null || true; \
			fi; \
		done; \
		wait $$API_PID $$WEB_PID 2>/dev/null || true; \
	}; \
	trap cleanup INT TERM EXIT; \
	ASPNETCORE_ENVIRONMENT=$(ASPNETCORE_ENVIRONMENT) ASPNETCORE_URLS=$(API_URL) dotnet run --project $(API_PROJECT) & \
	API_PID=$$!; \
	(cd $(WEB_DIR) && exec npm run dev) & \
	WEB_PID=$$!; \
	echo "Fickle dev started: API ($(API_URL), PID $$API_PID) | Web ($(WEB_URL), PID $$WEB_PID)"; \
	echo "Press Ctrl+C to stop both processes (PostgreSQL stays running; use 'make db-down' to stop it)."; \
	wait $$API_PID $$WEB_PID

# --- Build & test ---

build: build-web build-sdk-ts build-dotnet ## Build Admin SPA, TypeScript SDK, and .NET solution

build-web: web-install ## Build the Admin SPA into src/FlagService.Api/wwwroot
	cd $(WEB_DIR) && npm run build

build-sdk-ts: ## Build the @fickle/sdk TypeScript package
	@if [ ! -d "$(SDK_TS_DIR)/node_modules" ]; then \
		cd "$(SDK_TS_DIR)" && npm ci; \
	fi
	cd $(SDK_TS_DIR) && npm run build

build-dotnet: ## Restore and build the .NET solution with warnings as errors
	dotnet restore
	dotnet build --warnaserror --no-restore

test: test-dotnet test-sdk-ts test-web ## Run all .NET, TypeScript SDK, and Admin SPA checks/tests

test-unit: build-dotnet ## Run .NET unit tests only (no Docker required)
	dotnet test $(UNIT_TEST_PROJECT) --no-build

test-dotnet: build-dotnet ## Run all .NET unit and integration tests (requires Docker)
	dotnet test --no-build

test-sdk-ts: ## Typecheck, test, and build @fickle/sdk
	@if [ ! -d "$(SDK_TS_DIR)/node_modules" ]; then \
		cd "$(SDK_TS_DIR)" && npm ci; \
	fi
	cd $(SDK_TS_DIR) && npm run typecheck && npm test && npm run build

test-web: web-install ## Typecheck, test, and build the Admin SPA
	cd $(WEB_DIR) && npx tsc -b --noEmit && npm test && npm run build

# --- Multi-replica LISTEN/NOTIFY testing ---

multi-replica-up: db-up db-migrate ## Start two API replicas (ports 5001 & 5002) with shared PostgreSQL
	$(COMPOSE) --profile multi-replica up --build -d
	@echo "Replicas ready checks: http://localhost:5001/health/ready | http://localhost:5002/health/ready"

multi-replica-down: ## Stop the multi-replica Compose profile
	$(COMPOSE) --profile multi-replica down
