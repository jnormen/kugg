# Kugg, mallberoenden och arkitekturkontroll

Jämförelsen gäller `23f5613` den 16 december och `140b500` den 18 december. Samma beteenden finns i båda revisionerna.

## 40. Vilka beroenden styr körningen?

Kontrollfrågan var om en annan fabrik med egna steg, verktyg och utfall skulle få andra rättigheter eller vägar enbart på grund av namnen.

| Del | Bedömning och åtgärd |
|---|---|
| `ReportTone` och `BoardsApi.ReadingOrder` | Båda används bara när dashboarden visar filer. Färgtolkningen hör nu till dashboarden. Befintlig läsordning och färger finns kvar. `ChecksAndGitTests` kontrollerar kända rubriker och ett dokument utan omdöme. |
| `CardSummary.Description` | Oanvänd sammanfogning av `pr.md` och sammanfattningen, borttagen. Sparade PR-referenser kan fortfarande visas i sammanfattningen. |
| `InsightsTools.Learning` | `CHANGES` finns bara i den [dokumenterade äldre räknaren](workspace.md). Nya mätningar bygger på deklarerad omarbetning. `QualityMetricsTests` använder en fabrik där `PASS` betyder omarbete och `CHANGES` betyder leverans. |
| `SkillCatalog` | `experts/` avgränsar vilka råd en användare kan begära. `workflow/consult` kan ersätta standardinstruktionen för råd. Båda hör till [funktionen för rådgivning](workspace.md). De avgör varken stegordning eller skrivrättigheter. Att släppa mappkravet skulle ändra vilka roller som kan konsulteras. |
| `SkillProposals` | Tre kopior av regeln för giltigt historikformat kunde glida isär. Kontroll av källformat för SkillOpt ligger nu hos `RunnerOptimization`. Den CLI som utför optimeringen väljs separat. |
| `KuggTelemetry` och `StepDiagnostics` | Leverantörsnamn för spårning respektive textigenkänning av fel om saknad modell. Ingendera identifierar ett steg eller kräver en viss namngiven leverantör. Inget belägg för det påstådda kontraktsbrottet. |

## 41. En ny fil kunde kringgå kontrollen

Bekräftat äldre testfel. Den tidigare kontrollen granskade en lista över filer samt köfiler. Reguljäruttrycket krävde `==` och ett av tre medlemsnamn. Exempelvis `step.Id is "merge"` och en switch föll utanför.

`FactoryArchitectureTests` läser nu C#-syntaxträd i motorn, tavelladdningen och dashboarden. Kontrollerna prövar båda operandordningarna, mönster, switch, namngiven skill och `Equals` i en tidigare okänd klass. Kommentarer och egenvalda namn ska godtas. Den gamla kontrollen av PR-policy i motor och kö finns kvar med avgränsning för historiska kortdata. Roslyn används bara av testprojektet.

Kontrollen söker direkta jämförelser. Den kan inte bevisa att indirekta uppslag eller dynamiskt beräknade namn är fria från mallberoenden. Körningar med godtyckliga fabriker behövs fortfarande.
