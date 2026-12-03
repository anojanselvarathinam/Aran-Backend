# OpenRouteService configuration

The backend uses the HeiGIT host and the Directions GeoJSON POST endpoint. The client sends the API key in the `Authorization` header and sends coordinates as `[longitude, latitude]` pairs.

Configuration keys (environment variables use double underscores):

| .NET key | Environment variable | Default |
|---|---|---|
| `Routing:Enabled` | `Routing__Enabled` | `false` |
| `Routing:BaseUrl` | `Routing__BaseUrl` | `https://api.heigit.org` |
| `Routing:ApiKey` | `Routing__ApiKey` | unset |
| `Routing:TimeoutSeconds` | `Routing__TimeoutSeconds` | `10` |
| `Routing:DailyQuota` | `Routing__DailyQuota` | `1800` |
| `Routing:PerMinuteQuota` | `Routing__PerMinuteQuota` | `35` |

Set local User Secrets from the repository root:

```powershell
dotnet user-secrets set "Routing:ApiKey" "<your-key>" --project src/Aran.Api
dotnet user-secrets set "Routing:Enabled" "true" --project src/Aran.Api
```

Or set `Routing__ApiKey` and `Routing__Enabled` in the process environment. Do not put the key in appsettings or commit it. The defaults intentionally leave routing disabled. Requests are cached for five minutes, limited to five per authenticated provider per minute, and guarded by process-local daily and per-minute counters. Limits are configured conservatively below the account values supplied for this project. Counters and cache are in memory: they reset on restart and are not shared across backend instances. The app does not retry failed provider requests.

`GET /api/nearfix/jobs/{id}/navigation` is available to the assigned, active NearFix provider for accepted jobs in active states. It uses only saved provider and customer service coordinates. Routing errors return an unavailable result without exposing provider response bodies. This endpoint does not set or alter transport charges.

The existing NearFix consent snapshot stores consent to the admin rate version, but not a road distance and calculated amount. Therefore it is not sufficient authorization to collect a routing-derived fee. No transport charge is added to payments until that consent workflow is extended and approved. No schema migration was needed for this routing and navigation stage.

The HeiGIT API contract documents POST directions endpoints and GeoJSON return types in the [official openrouteservice repository](https://github.com/GIScience/openrouteservice/blob/main/docs/api-reference/endpoints/directions/requests-and-return-types.md). The `Authorization` header carries the API key.
