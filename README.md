# Lead Orbit API

Shared ASP.NET Core Web API for the Lead Orbit Flutter mobile client and React web portal.

## Architecture

- `LeadOrbit.Api` - HTTP endpoints, middleware, authentication boundary and startup.
- `LeadOrbit.Application` - use cases, contracts and workflows.
- `LeadOrbit.Domain` - entities, enums and business rules.
- `LeadOrbit.Infrastructure` - MySQL persistence, synchronization and integrations.

Clients never connect directly to MySQL. All organization and customer authorization is enforced by this API.

## Run locally

```powershell
dotnet restore LeadOrbit.slnx
dotnet run --project src/LeadOrbit.Api/LeadOrbit.Api.csproj --urls http://0.0.0.0:5184
```

Health check: `GET /health`

Configure MySQL and Brevo through environment variables or user-secrets. Never commit credentials.

## Related repositories

- Mobile: https://github.com/ronald-amancio/leadorbit-mobile
- Web: https://github.com/ronald-amancio/leadorbit-web

