# Kugg, CI och distribution

Jämförelsen gäller `23f5613` den 16 december och `140b500` den 18 december. Riskerna i tabellen fanns redan vid den första revisionen. Den senare ändringen av releaseanteckningar ändrade inte vilka tester som krävdes.

| Nr | Bedömning | Åtgärd och avgränsning |
|---|---|---|
| 42 | Bekräftat | Testerna kunde gå igenom enbart mot fillagring. Ett separat obligatoriskt Ubuntu-jobb kör nu `tools/check-postgres.ps1 -Runtime docker` mot filer och en tillfällig PostgreSQL-databas. Publicering av serveravbildning och paket kräver godkänt resultat. Lokal pre-push behåller sina tidigare krav. |
| 43 | Delvis bekräftat | Publicering gällde ett lyckat bygge av aktuell topp på `main` i huvudrepot. Nyare commits och redan publicerade versioner hade särskilda skydd. Vanlig Chrome-selektion och fem WebKit-fall krävdes. Nu krävs hela Chrome-sviten och de fem WebKit-fallen för publicering. Taggar och manuellt fullständigt val kör båda sviterna i sin helhet. Git-hooken saknades i den undersökta klonen. Det avgör inte om `tools/pre-push` körts manuellt. |
| 44 | Bekräftat | AKS-mallen hade redan en beredskapskontroll. Den har nu CPU- och minnesbegäran, minnesgräns och separata kontroller av start och livstecken via `/alive`. En otillgänglig databas eller full volym ska kunna ge rött på `/health` utan en omstartsloop. Resurserna är startvärden som måste utvärderas mot faktisk last. |
| 48 | Blandat | SDK-val och basbilder kunde förändras mellan körningar. `global.json` väljer nu stabila 11.0-versioner från 11.0.100 med samma versionsserie som Actions. Dockerfilens båda basbilder är låsta till plattformsoberoende manifest. Dependabot bevakar Dockerfilen i roten, NuGet och Actions. Avsaknad av central pakethantering gav inget påvisat fel i den här jämförelsen. |

## Vad som har verifierats

- Den samordnade lagringskörningen gick igenom med 37 tester mot filer och 37 mot den tillfälliga databasen. Det visar vad skriptet testar. Den nya GitHub Actions-kedjan har ännu inte körts på GitHubs värdar.
- `kubectl kustomize deploy/aks` återgav båda `/alive`-kontrollerna med `Host` satt till `localhost:5171`, den befintliga beredskapskontrollen och vald ingressvärd. [Kubernetes skiljer mellan start, livstecken och beredskap](https://kubernetes.io/docs/concepts/workloads/pods/probes/). Inget kluster ändrades.
- Det lokala SDK-valet blev 11.0.101. [Microsoft beskriver hur latestFeature väljer SDK](https://learn.microsoft.com/en-us/dotnet/core/tools/global-json). Microsofts register för SDK 11.0.101 och ASP.NET 11.0.1 gav samma manifest som de lokala bilderna. Båda innehåller Linux för amd64 och arm64.
- Den 18 december fanns stabila [EF Core Relational 11.0.1](https://www.nuget.org/packages/Microsoft.EntityFrameworkCore.Relational/11.0.1), [Npgsql 11.0.0](https://www.nuget.org/packages/Npgsql/11.0.0) och [PostgreSQL-providern 11.0.0](https://www.nuget.org/packages/Npgsql.EntityFrameworkCore.PostgreSQL/11.0.0). [Microsoft stöder EF Core 10 till november 2028](https://learn.microsoft.com/en-us/ef/core/what-is-new/). En 10.x-referens i ett projekt för .NET 11 är därför inte i sig ett belägg för ett fel. Huvudversionerna lämnades kvar.
