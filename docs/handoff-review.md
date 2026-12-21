# Handoff: genomgång av Kugg efter idéer från ai-software-factory

Skriven 2026-12-12. Läs den här filen först, sedan `AGENTS.md` och `docs/incidents.md`.
Ta bort filen när punkterna nedan är avklarade: den är en arbetsanteckning, inte dokumentation.

## Bakgrund

Vi jämförde Kugg med https://github.com/coleam00/ai-software-factory och valde ut sju idéer.
Ägaren (Johan) vill ha korta svar på svenska i vanlig text, och bestämmer själv i varje vägval.

| # | Idé | Läge |
| --- | --- | --- |
| 1 | Dolda scenarier (holdout) som byggaren inte ser | Inte påbörjad. Väntar på samtal, se "Öppna frågor" |
| 2 | Mutationstest av testerna | Klar och committad |
| 3 | Kontrollkoden körs från basgrenen | Behövdes inte: `config.md` och skills läses från brädets mapp och sparade version, inte från kortets checkout |
| 4 | "Får aldrig bli"-lista | Klar och committad (`## Out of scope` i brädets `config.md`, intake avvisar) |
| 5 | "Tomt svar är inte nej" | De elva rättningarna ingår i det fristående repot. Alla sex besluten ingår i `c0d931a`. |
| 6 | Mät hur ofta steg stoppar kort | Räknas fram och committat. Visas inte i dashboarden än |
| 7 | Incidentlogg | Klar: `kugg/docs/incidents.md`, och `kugg/AGENTS.md` pekar dit |

Dessutom byggt på ägarens begäran: ett steg kan stängas av med `disabled: true` och
`whenDisabled: <utfall>` i steg-YAML, med kryssrutan **Run this step** i brädeditorn.
Mallens mutationssteg (`mutation`, mellan `gate` och `acceptance`) är avstängt som standard.

## Vad som är committat

Committarna `b348352` och `a2e5f29` (gjorda av ägaren under arbetet) innehåller:

- Avstängda steg: `StepDefinition.Disabled`/`WhenDisabled`, `Workflow.SkipDisabled`, loaderns kontroller,
  editorn, flödeskartan, handboken och `DisabledStepTests.cs`.
- Skillen `workflow/mutation-check` och `Template/step-mutation.yaml`. Stryker.NET 5.2.0 är provkörd
  för hand mot `Kugg.Tests` med `dnx dotnet-stryker -- --test-runner mtp` (xUnit v3 + MTP, .NET 11): fungerar.
- `## Out of scope` i `RepoConfig.BoardDefaults` och regeln i `workflow/intake`.
- Stopp-andel per steg i `InsightsTools` (`StepDecisions`, `StepStops`) och `InsightsStopsTests.cs`.
- Incidentloggen.

## Historik från Lindex.Cli före flytten (genomgången "tomt svar är inte nej")

Hela Release-sviten var grön i Chrome efter ändringarna (970 godkända, 2 hoppas över på macOS).
Edge är inte kört: Edge finns inte på maskinen.

| Fil | Rättning |
| --- | --- |
| `Infrastructure/Git/GitCli.cs` `EnsureWorktreeAsync` | En mapp som hade filer men ingen `.git` raderas inte längre när `worktree add` misslyckas |
| `Infrastructure/Git/GitCli.cs` `CleanHeadAsync` | Kastar när git misslyckas i stället för att svara "har ändringar" |
| `Infrastructure/Git/GitCli.cs` `RestoreAsync` | Jämför committen, så en gren som flyttats bakåt återställs |
| `Infrastructure/Git/GitCli.cs` `SyncWithBaseAsync` | Svarar inte "up to date" när jämförelsen misslyckas (metoden saknar anropare i dag) |
| `Boards/WorkspaceRepos.cs` | `Add`, `Remove` och `Join` läser listan strikt (`Known`) och skriver inte från en oläsbar fil |
| `Features/Repositories/RepoRegistry.cs` `Remember` | Kastar på trasig `repos.json` i stället för att skriva över den |
| `Boards/SkillCatalog.cs` + `BoardDefinitionLoader.cs` | `SkillEntry.HeaderError`: ett bräde vägras när en medlems primära skill har oläsbart huvud |
| `Features/CardExecution/StepRunner.cs` `HasContent` | En rapport med bara tomrader räknas inte som levererad |
| `Features/CardExecution/StepRunner.cs` `NeverStarted` | Kräver också att agenten inte använt något verktyg (`Signals.Count == 0`) |
| `Kugg.Dashboard/BoardTools.cs` `Card` | `get_card` returnerar läsfelet i stället för "No card" |
| `Kugg.Dashboard/DashboardServer.cs` + `DashboardLog.cs` | Återstart vid serverstart körs per bräde och loggar det som inte gick att kontrollera |
| `tests/Kugg.Tests/Features/CardExecution/UnknownIsNotNoTests.cs` | Tio nya tester |
| `docs/incidents.md` | Post om genomgången |

Utan eget test: `get_card`, återstarten vid serverstart och `NeverStarted`.

Två ändringar togs tillbaka eftersom befintliga tester uttryckligen kräver nuvarande beteende
(se beslut 5 och 6).

## Beslut som ägaren har tagit

Alla sex är genomförda och pushade till main i `c0d931a`. Varje punkt beskriver först det tidigare beteendet och sedan beslutet. Release-bygget i det fristående repot gick igenom utan varningar. 745 tester godkändes, varav 73 i Chrome. Två Windows-tester hoppades över på macOS. Även 73 Edge-tester gick igenom med en temporärt uppackad Edge och fysisk ljudutgång avstängd efter att ljudklockan stannat i normalläget. Se den lokala rapporten i `artifacts/review/Kugg-granskning.md`.

Även `get_step` visar nu `disabled` och `whenDisabled`. Dashboarden kan skapa och öppna repo-workspaces i `.kugg/workspaces/<id>/`. Kugg sparar kopplingen lokalt och söker inte igenom andra repon. **Disconnect** lämnar filerna kvar. **Global** är standard. Vi avvaktar med `apiVersion`.

1. **Okänd kostnad räknas som 0 mot `maxCostUsd`.** `Workflow.Spent` gör `KnownCostUsd ?? 0m`.
   Codex rapporterar aldrig kostnad, Copilot ibland inte, och en Claude-körning som dödas av
   tidsgräns får ingen. Ett kostnadstak nås alltså aldrig med Codex.
   Beslut: kryssrutan **Enable cost limit** är av som standard. Utan tak kör kortet vidare
   även vid okänd kostnad. Befintliga tavlor med `maxCostUsd` får kryssrutan markerad.
   Med tak pausar `LimitReached` när taket nås eller det finns körningar med okänd kostnad som ägaren inte
   godkänt, med texten "minst X". `ExtendLimits` minns hur många som godkänts.

2. **En kortägare på "annan maskin" räknas som levande för alltid.** `JobOwner.IsAlive` i `Card.cs`
   svarar `true` när värdnamnet skiljer sig eller processen inte går att inspektera. Följder:
   `CardAction.Available` ger bara Stop, `Cards.RequestStop` skriver en fil ingen läser och säger
   "stop requested", `DashboardServer.ShouldReofferCard` hoppar över kortet. Händer när serverns
   container återskapas (nytt värdnamn) eller när datorn byter värdnamn efter en krasch.
   Beslut: på lokal disk får Kugg markera kortet som stoppat för återupptagning om Kugg
   kan ta och hålla `CardStore.RunnerLease` under ändringen. På nätverksdisk krävs
   manuell frigöring ("Release card").

3. **En levande runner dödförklaras när lånetiden gått ut.** `RunnerQueue.Held` vägrar när
   `waiting.Expires <= now` även om `LeaseId` är oförändrat, alltså även när ingen annan tagit
   steget. Efter 15 minuters viloläge avbryts agenten, och tre gånger ger "3 runners in a row
   stopped answering".
   Beslut: följ runnerkontraktet i `spec-delad-server.html`. Efter viloläge eller nätavbrott
   begär runnern automatiskt en ny lease när den gamla löpt ut. Servern tilldelar den atomärt
   om uppdraget är ledigt och runnern behörig. En utgången lease får aldrig användas för puls,
   push eller rapport. Samma runner får återanvända ett färdigt, verifierat resultat om ingen
   annan tagit över och besök, indata och godkänd commit är oförändrade. Annars kör den
   behöriga innehavaren om steget från senast godkända commit.

4. **Lean-läget faller bort när `claude --help` inte svarar.** `AgentCli.cs` rad ~141: `help is null`
   ger inga lean-flaggor och ingen verktygslista, och agenten kör med allt. En kommentar säger att
   det är medvetet.
   Codex och Copilot ignorerar i dag `Lean` och `AllowedTools`, trots klasskommentaren.
   Beslut: håll verktygsval och skrivskydd separata. Använd skillens verktygslista där
   CLI:t har stöd. Codex saknar motsvarighet och kör vidare med en varning. Ett uttryckligt
   lean-krav måste kunna uppfyllas. Inför ingen separat behörighetsmodell för fjärrkörning.

5. **`agentTools` med okänt värde betyder "alla verktyg".** `RepoConfig.Parse`. Testet
   `BoardConfigTests.Parse_UsesAllAgentToolsByDefault_AndEnablesLeanWhenConfigured` kräver att
   `agentTools: some` ger `all`.
   Beslut: ett ogiltigt värde ger ett tydligt konfigurationsfel. Om inställningen
   saknas helt gäller fortfarande `all`. Uppdatera testet.

6. **Ett steg med en enda utgång läser allt agenten skriver som `completed`.** `StepRunner.Chosen`.
   Även `FAIL`. Testet `BoardEngineTests.Chosen_NeedsNoChoice_When_TheStepHasOneAutomaticExit`
   kräver att `LGTM` godtas.
   Beslut: giltig rapport med tomt utfall eller completed går vidare. ASK fungerar som förut.
   Annat utfall ger ett nytt försök och sedan Failed. Deklarerade utfall på andra steg påverkas inte.

## Öppna frågor från tidigare i samtalet

- **Dolda scenarier.** Ägaren förstod inte än vem som ska skriva dem och hur. Förklarat hittills:
  de kompletterar acceptanskriterierna, byggaren ser dem inte, en separat agent skriver dem från
  beställningen. Två varianter: per kort (skrivs i spec-steget, verifieras i acceptanssteget) eller
  per bräde (ägaren underhåller dem). Med bara skills blir skyddet en regel, inget lås: ett riktigt
  lås kräver en motorändring.
- **Var stopp-andelen ska visas i dashboarden.** Förslag: ny flik "Steps" bredvid Agents i Insights,
  med samma tabellmönster. Alternativ: en panel på Overview. `dashboard-monitor.js` räknar sina
  siffror själv i webbläsaren, så beräkningen i `InsightsTools.StepDecisions` behöver en JS-kopia.
  Repots regler kräver en prototyp med varianter när valet inte är givet.

## Mindre saker som inte är gjorda

- Skillen `workflow/mutation-check` är inte körd av en agent i ett riktigt kort.
- Kontrollera gärna Edge-ljudet igen efter viloläge på en dator med aktiv ljudutgång.

## Osäkert, inte avgjort från koden

- `CardWorktrees.RecordMergeCommitAsync` antar att basgrenens topp är kortets merge.
- `RunnerAuthorization.DemandAsync` saknar anropare i produktionskoden.
- `JobOwner.IsAlive` på Linux: `Process.StartTime` kan flytta sig med klockan.
- `CardStore.RunnerLease` på filsystem utan `flock` (nätverksdisk) kanske inte utesluter något.
- Ett kort utan `Repo` på ett bräde som kräver repo matchar vilken runner som helst (`RemoteRunner.Placement.cs`).
- Cachen för saknade modeller (`MissingModels`) kan träffa tillfälliga fel som "not available".

## Kommandon

    dotnet build Kugg.slnx -c Release
    dotnet test --solution Kugg.slnx -c Release --no-build
    PW_CHANNEL=msedge dotnet run --project tests/Kugg.Browser.Tests -c Release --no-build
    dotnet run --project tests/Kugg.Tests -c Release -- --filter-class Kugg.Tests.Features.CardExecution.UnknownIsNotNoTests
    dotnet run --project tests/Kugg.Browser.Tests -c Release -- --filter-class Kugg.Browser.Tests.Features.Boards.BoardConfigurationTests

`pwsh` finns inte på maskinen, så `./test.ps1` går inte att köra.
