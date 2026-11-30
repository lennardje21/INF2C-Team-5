# Afhankelijkheden en beveiligingsupdates

| Onderdeel | Bron | Directe afhankelijkheden |
| --- | --- | --- |
| CargoHub API | `C# WMS/src/CargoHub.Api/CargoHub.Api.csproj` | ASP.NET Core OpenAPI, MySqlConnector, Scalar.AspNetCore, SocketIOClient |
| CargoHub-tests | `C# WMS/tests/CargoHub.Tests/CargoHub.Tests.csproj` | ASP.NET Core MVC Testing, MySqlConnector, Coverlet, Microsoft.NET.Test.Sdk, Testcontainers.MySql, xUnit en de Visual Studio-runner |
| Containerbuild | `C# WMS/Dockerfile` | .NET SDK- en ASP.NET-runtime-images |
| Lokale en productieomgeving | `C# WMS/docker-compose.yml` en `C# WMS/deploy/docker-compose.prod.yml` | MySQL, Mailpit, nginx en het eigen CargoHub-image |
| CI/CD | `.github/workflows/ci-cd.yml` | checkout, setup-dotnet, setup-python en upload-artifact |

De benchmark- en verificatieprojecten onder `benchmarks/` hebben geen directe NuGet-pakketten. De Python WMS heeft geen pakketmanifest. De uptimeverificatie gebruikt een Uptime Kuma-image met een vastgelegde digest in `benchmarks/uptime/verify.sh`. Controleer die pin handmatig bij een update. De k6-loadtests gebruiken modules uit de k6-runtime.

Dependabot controleert de NuGet-projecten, Dockerfile, Compose-bestanden en GitHub Actions wekelijks zodra de configuratie op de standaardbranch staat. Het eigen CargoHub-image volgt de release van deze repository via `IMAGE_TAG`.

Een repositorybeheerder activeert **Dependency graph**, **Dependabot alerts** en **Dependabot security updates** onder **Settings → Security → Advanced Security**. Controleer daarna **Security → Dependabot** op openstaande meldingen. Beoordeel update-PR's en laat CI slagen voordat ze worden gemerged.
