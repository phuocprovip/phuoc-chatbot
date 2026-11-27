# Running Phuoc-AI with Docker

Docker runs the app in a container: a small Linux box that already has .NET in it. Your project
folder only needs Docker Desktop, not the .NET SDK (except for the one migration step below).

The setup has three files:

| File | What it does |
|---|---|
| `Dockerfile` | Recipe for the app **image**: compile with the .NET SDK, then copy the result into a smaller runtime-only image. |
| `.dockerignore` | Files kept out of the image: build output, and `appsettings.json` because it holds your API key and DB password. |
| `compose.yaml` | Runs two **containers** together: `app` (Phuoc-AI) and `db` (PostgreSQL with pgvector). |

Things that change often are **mounted** from your project folder at run time instead of copied into
the image: `appsettings.json`, `Persona.md`, `Knowledge/` and `Evals/`. Editing them never needs a rebuild.

## 1. Start Docker Desktop

Open Docker Desktop and wait until it shows "Engine running". Check from PowerShell:

```powershell
docker info
```

If you get *"cannot find the file specified ... docker_engine"*, the engine isn't running yet.

## 2. Build and start the database

```powershell
docker compose up -d db
```

`-d` runs it in the background. The first run downloads the `pgvector/pgvector` image.
The data lives in a Docker **volume** named `pgdata`, so it survives restarts.

The database is reachable from your machine on port **5433** (5432 is taken by your local PostgreSQL).

## 3. Create the tables (once, and after every new migration)

The new database is empty. Apply the EF Core migrations from your machine, pointing at the container:

```powershell
dotnet tool restore
```

```powershell
$env:ConnectionStrings__Default = "Host=localhost;Port=5433;Database=phuoc-rag;Username=postgres;Password=postgres"; dotnet ef database update; Remove-Item Env:ConnectionStrings__Default
```

The environment variable overrides the connection string in `appsettings.json` for that one
command, then it's removed so later `dotnet run`s use your normal database again.

## 4. Load your knowledge

```powershell
docker compose run --rm app ingest
```

`run` starts a one-off `app` container with the given arguments (`ingest`), and `--rm` deletes the
container when it exits. Re-run this after editing files in `Knowledge/`.

## 5. Start the web UI

```powershell
docker compose up -d --build
```

Open <http://localhost:5080>. The log line says `http://0.0.0.0:5080` because inside the
container the app listens on every interface; `compose.yaml` publishes it on `127.0.0.1` only,
so nobody else on the network can reach it (the UI has no sign-in).

`--build` rebuilds the image first. Use it whenever you change C# code or `wwwroot/`.

## Other commands

Console chat (`-it` gives it your keyboard):

```powershell
docker compose run --rm -it app chat --debug
```

Evals (results land in `Evals/results/` in your project folder):

```powershell
docker compose run --rm app eval --no-judge
```

See the logs:

```powershell
docker compose logs -f app
```

Stop everything (data is kept):

```powershell
docker compose down
```

Stop everything **and delete the database data** (you'll need steps 3 and 4 again):

```powershell
docker compose down -v
```

## Using your Azure database instead of the local one

In `compose.yaml`, delete the `ConnectionStrings__Default:` line under `app`. The app then uses the
connection string from `appsettings.json`. Skip steps 2–3 (the Azure database already has its tables).

Microsoft Entra sign-in (a connection string with no password) does **not** work in the container:
it relies on `az login` on your machine, and the container has no Azure CLI. Keep a password in the
connection string when running in Docker.

## How settings reach the app

`AppConfig` reads `appsettings.json`, then environment variables, and the later one wins.
`__` stands for the `:` between sections, so `ConnectionStrings__Default` overrides
`"ConnectionStrings": { "Default": ... }`. That's how `compose.yaml` and the `Dockerfile`
(`Web__Url`) change settings without editing the JSON file.

## Troubleshooting

| Symptom | Fix |
|---|---|
| `relation "Memories" does not exist` | Run step 3. |
| `Missing setting 'AzureOpenAI:...'` | `appsettings.json` isn't next to `compose.yaml`, or a key is empty. |
| `port is already allocated` | Another program uses 5080 or 5433. Change the left number in `ports:` (e.g. `"127.0.0.1:5081:5080"`). |
| Code change doesn't show up | Add `--build` to `docker compose up`. |
| Knowledge edit doesn't show up | Run `docker compose run --rm app ingest`. |
