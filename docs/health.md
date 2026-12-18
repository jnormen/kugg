# Kugg · kontroll av 49 fynd den 18 december 2026

**Sju nummer innehåller något som tillkom efter 16 december.** I alla sju fanns också en äldre mekanism. För de övriga 42 går den rapporterade mekanismen, testluckan eller konventionen att spåra till den äldre koden. Ingen hel punkt har kunnat dateras som en helt ny regression under intervallet. Siffran 49 räknar rubriker. En rubrik kan gälla flera fel eller innehålla ett felaktigt antagande.

Jag har valt sista revisionen den 16 december, `23f5613`, som jämförelsepunkt. Granskningen gäller kod fram till `140b500` (0.2.80) och rättningar i arbetskopian. Det saknas en revisionsmärkt lista från föregående granskning. Git kan visa när en mekanism fanns, men inte om en tidigare granskare hade sett den. Datering bygger på jämförelse av ansvar och kod, inklusive flyttade tester. Körda motprov gäller arbetskopian. Ett test som inte nådde rätt förutsättning räknas inte som ett reproducerat fel.

## Vad som faktiskt tillkom

| Nr | Nytt i jämförelsen | Fanns redan |
|---|---|---|
| 7 | Exklusivitet i `7ae189e` låter en blockerad leverans hålla kvar samma repo och målgren för andra exklusiva steg. | Journalen och återförsöken. |
| 15 | Koppling och frånkoppling av runner-repon i `1118e02` ökade antalet anrop som väntar synkront. | Låsväntan på andra vägar. |
| 32 | Även runnerpaketet kan hämtas separat efter `1118e02`. | Paket och kontrollsumma från samma källa. |
| 33 | Fler slags repolänkar kan ge samma namn efter `1118e02`. | Val av första träff och felaktig riskmärkning på flera verktyg. |
| 36 | Optimize-länken i `305b8b7` kunde öppna en oavsiktlig dialog. | Klick i Signals tolkades som kortklick. |
| 38, 46 | `askAfterVisits` i `7ae189e` saknades i en simulator och saknade ett oberoende motorprov. | Olika hopp över avstängda steg och mallbundna prov av återläsning. |

## Varje fynd och dess motprov

- [1, 26–33 och 49 om serve-flaggorna · CLI, uppdatering och MCP](health-cli.md)
- [2–15 och 23 · runner, motor och lagring](#runner-och-motor)
- [15–22, 24–25 · arbetsytor, tavlor och PostgreSQL](health-boards.md)
- [34–39 · dashboard, editor och simulering](health-frontend.md)
- [40–41 · mallberoenden och arkitekturkontroll](health-architecture.md)
- [42–44 och 48 · CI, paket och AKS](health-ci.md)
- [45–47 · tester och tillförlitlighet](health-tests.md)
- [49 · anropsvägar](#anropsvägar)

## Runner och motor

| Nr | Bedömning | Försök, ändring och begränsning |
|---|---|---|
| 2 | Äldre, delvis rätt | Händelser efter nummer 200 försvann ur bevakningen. Annan information som stegslut kunde fortfarande komma fram. Nu räknas utgångna händelser och en lucka anges. `CardWaitStreamTests` sparar, läser om, fortsätter från en känd position och upprepar en gammal puls. Redan förlorad historik kan inte återskapas. |
| 3 | Äldre, bekräftat med undantag | En förlorad lease räcker inte för att radera en referens. En annan maskin kan behöva den för att bekräfta en sparad publicering. Kön kan nu begära städning när ett tilldelnings-id avslutats efter avbrott, fel vid publicering eller flera försök. Git-provet använder två kloner, en flyttad gren, en referens med avvikande hash och ett annat uppdrag. Bara den exakta tillfälliga referensen får tas bort. Kräver en uppdaterad runner med rätt repo. Ingen massradering av historiska grenar. |
| 4 | Äldre, bekräftat | Varianter av `stop.request`, `runner.lock` och auktoriseringsfilen avvisas skiftlägesoberoende vid överföring. Testet jämför namnen explicit, även på skiftlägeskänsliga system. |
| 5 | Äldre, bekräftat för separata kortlager | Samma kort-id i två lager gav en kvarvarande lokal rapport. Runnern isolerar nu sina kopior och tar bort den egna efter bekräftad framgång. Testet kräver samtidigt att serverns rapport finns kvar. Ofullständiga leveranser, avbrutna körningar, äldre kopior och utelämnade loggar kan fortfarande behöva hanteras lokalt. |
| 6 | Äldre, bekräftat | En annan värd kan vara vid liv. Nya fristående agentkörningar håller ett eget lås under hela körningen. Testet byter värdnamn och jämför ett hållet med ett frigivet lås. Äldre poster utan låsbevis på annan värd kräver kontroll. |
| 7 | Blandat | Blockeringen kunde återskapas med en mapp där en rapportfil skulle skrivas. Kortet får ett meddelande och kön visar väntan även om kortet inte kan skrivas. En ny körning ovanpå en halvt applicerad leverans vore osäker. Automatisk återhämtning fortsätter efter tio sekunder vid nästa förfrågan, även efter omstart. Ett permanent lagringsfel kräver att lagringen repareras. |
| 8 | Äldre | Redan i jämförelserevisionen kunde katalogradering ersätta ett fel. Testet tar undan katalogen medan statusrapporteringen misslyckas. Det ursprungliga felet ska bestå och städfelet ska loggas. |
| 9 | Äldre, delvis rätt | Vanliga anslutningsfel loggades redan. Ett oväntat rapporteringsfel i en parallell körning ska loggas med kort och steg även under nedstängning. Vid okänd leveransstatus kan leasen fortfarande behöva löpa ut för att undvika dubbla resultat. |
| 10 | Äldre, reproducerat | En Python-process startade ett barn som ärvde utdataströmmarna och avslutades själv. Både strömning och insamling nådde tidigare provets avbrottsgräns. Nu avbryts läsning med ett tydligt fel tre sekunder efter huvudprocessens slut om strömmarna fortfarande är öppna. Inga garantier om att frikopplade processer dödas. |
| 11 | Äldre, villkorad risk | Den lokala serverprocessen kunde leva längre än kortets körning. Det nya provet läser en kvarlämnad ägarpost i samma process, före och efter en markerad misslyckad frigöring. Bara den drabbade körningen markeras som avbruten. Chrome avslöjade att en tidigare lösning kunde ge en gammal version av ett stoppat kort för tidigt. Ett id för körningen skiljer fallen åt. Ett verkligt diskfel i sista skrivningen har inte injicerats. |
| 12 | Äldre lucka, delvis rätt | Servern hade redan en startspärr. Att starta navigeringen räcker ändå inte när en kortskrivning måste vänta. Det första försöket gav 503 i provet med låst tavla. Nu väntar anrop på just sin tilldelning före ägarkontrollen och får 200 när låset släpps. Längre väntan ger ett återförsökbart 503. Startfel loggas. Det ursprungliga påståendet om förlorat arbete vid varje omstart saknar stöd. |
| 13 | Äldre, reproducerat | Ett HTTP-test ändrar registret efter beviljad tilldelning men före läst svar. Tidigare försvann uppdraget för runnern. Nu väcks enbart en ledig väntan på servern. En äldre server kan behöva vänta till nästa ordinarie hämtning. |
| 14 | Äldre, delvis rätt | Sex loggar och ett litet resultat sprängde den totala budgeten. Resultat prioriteras nu och överskjutande loggar lämnas lokalt. Gränserna gäller fortfarande för leveranser. Den påstådda automatiska omkörningen är inte visad. |
| 15 | Blandat | Navigering, agenternas statusuppdateringar, steg och pulser använder nu fler asynkrona lås och skrivningar. [Lagringsproven](health-boards.md) skiljer väntan på lås från själva diskarbetet. Ingen utfästelse om en helt asynkron motor eller uppmätt prestandavinst. |
| 23 | Äldre, bekräftat | En oläsbar post stoppade uppstart. Testet blandar en läsbar och en trasig fil. Den trasiga bevaras och loggas separat utan att skymma giltiga uppdrag. |

## Anropsvägar

Fynd 49 gäller äldre kod. Den separata skrivvägen `POST /api/workspace/skill` var registrerad men saknade användare i dashboarden. Den har tagits bort. Bibliotekets API under `/api/skills` ansvarar för redigering och `/api/workspace/memory` finns kvar. Eventuella egna klienter till den äldre adressen behöver byta.

`BoardInstaller` anropade `RepoProfile.Inspect` och använde endast `HasFrontend`. Installationen kan nu sluta söka vid första träff. Testerna jämför detta med den fullständiga publika inspektionen. `RunShellAsync` och `RunTimedAsync` har tester och saknar interna produktionsanrop. De publika metoderna behölls eftersom en intern sökning inte utesluter externa användare. [Serve-flaggorna har anropare](health-cli.md).

## Nästa jämförelse

Spara granskat Git-id och kör samma prov för respektive ansvar igen. Märk en tidigare känd mekanism som återfall först när det finns en mellanliggande revision där samma test går igenom. Redovisa nya testluckor separat från nya produktionsfel. En filflytt, en ny rapport eller fler sökta filer visar inte i sig att fler fel har tillkommit.
