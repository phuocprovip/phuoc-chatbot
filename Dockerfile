# Two stages: build with the full SDK, then copy only the compiled app into a small runtime image.

# ---- Stage 1: build ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first, on its own layer: it only re-runs when the .csproj changes, so code edits rebuild fast.
COPY Phuoc-AI.csproj ./
RUN dotnet restore

COPY . ./
RUN dotnet publish Phuoc-AI.csproj -c Release -o /app --no-restore

# ---- Stage 2: run ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app ./

# Inside a container the app must listen on all interfaces, not just localhost,
# or Docker's port mapping can't reach it. compose.yaml still only exposes it on your machine.
ENV Web__Url=http://0.0.0.0:5080
EXPOSE 5080

# Settings (appsettings.json), Persona.md, Knowledge/ and Evals/ are NOT baked in:
# compose.yaml mounts them from the project folder at run time.

# Any arguments after the image name become the command: `ingest`, `chat`, `eval`... none = web UI.
ENTRYPOINT ["dotnet", "Phuoc-AI.dll"]
