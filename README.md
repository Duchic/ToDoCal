# ToDoCal pro Windows

Google Kalendář a Todoist v jednom desktopovém přehledu s českým a anglickým rozhraním. Po prvním spuštění si lze vše vyzkoušet s ukázkovými daty.

## Spuštění

Otevřete `dist/ToDoCal.exe`. Sestavení je určené pro Windows x64 s [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

Ze zdrojů lze aplikaci spustit příkazem `dotnet run` z této složky. Pro sestavení spustitelné verze použijte .NET 10 SDK a příkaz:

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

## Ovládání

- Hlavní okno nabízí časovou osu pro den, tři dny a týden a mřížku pro měsíc. Kliknutím na datum v měsíční mřížce otevřete jeho denní osu. Kliknutí na položku otevře detail.
- **Agenda** zobrazuje souvislý seznam na 14 dní. Šipky posouvají zobrazené období po 14 dnech. V měsíční mřížce tlačítko **+ další** otevře úplný seznam položek vybraného dne.
- Klávesou **F11** přepnete celou obrazovku. **Esc** ukončí režim celé obrazovky. **F5** obnoví data. Při spuštěné aplikaci se data automaticky obnovují přibližně po pěti minutách.
- **Ctrl+K** nebo **Hledat** otevře vyhledávání podle názvu v zobrazených kalendářích a projektech. Todoist zahrnuje i otevřené úkoly bez termínu. Pro události Google se prohledává dvanáct měsíců kolem vybraného dne a šipky přepínají období. Klávesou **Enter** otevřete detail, tlačítkem **Přejít na den** otevřete časovou osu položky s termínem.
- Ozubené kolečko vedle názvu otevře **Nastavení**. V části **Vzhled** lze přepnout mezi režimy **Světlý**, **Tmavý** a **Černý** a samostatně vybrat **Barvu rozhraní**. Černý režim používá neutrální pozadí. Obě volby platí ihned a uloží se pro příští spuštění.
- V **Nastavení → Vzhled → Jazyk** přepnete mezi **Češtinou** a **English**. Jazyk se změní ihned a uloží se pro příští spuštění.
- V **Nastavení → Vzhled → Velikost textu v kalendáři** nastavíte jednu velikost pro pohledy **Den**, **3 dny** a **Týden** a druhou pro **Měsíc**. Změny se projeví ihned a uloží se.
- V části **Pracovní hodiny** nastavíte, u kterého času se má časová osa otevírat a od kdy se mají odlišit hodiny po práci. Volitelně skryjete sobotu a neděli v týdenním přehledu.
- V části **Plánování** nastavíte výchozí délku pro úkoly, kterým přetažením přidáváte čas na časové ose. Výchozí hodnota je 30 minut. Úkol s vlastní délkou si ji při přesunu ponechá.
- V hlavním okně použijte **+ Událost** nebo **+ Úkol**. Pro úpravu otevřete detail existující položky a zvolte **Upravit**. U nové položky vybíráte kalendář nebo projekt.
- Dvojklikem do volného místa na časové ose vyberete začátek nové položky. Tažením z volného místa vyberete i délku. Poté zvolíte **Nová událost** nebo **Nový úkol** a doplníte předvyplněný formulář.
- V měsíčním pohledu dvojklikněte na číslo dne nebo do volného místa v jeho buňce. Nabídka otevře formulář nové události nebo úkolu s předvyplněným datem.
- Záhlaví dne na časové ose ukazuje obsazený čas vůči nastaveným pracovním hodinám. Překryvy událostí a úkolů se započítají jednou. Termíny dokončení a položky bez konkrétního času do vytížení nevstupují.
- Pravým kliknutím na položku ji přeplánujete na zítřek, za tři dny, na pondělí příštího týdne nebo na vybrané datum. Připadne-li volba **Za 3 dny** na víkend, použije se pondělí. Úkolům Todoistu můžete také měnit prioritu, nastavit samostatný termín dokončení a přesunout je do jiného projektu nebo sekce.
- Termíny dokončení mají v kalendáři růžovou vlaječku. Na časové ose jsou v řádku **Dokončit do**, v měsíci přímo v příslušném dni. Vlaječka otevře detail úkolu.
- Časovou osu přiblížíte tlačítky **−** a **+** nebo pomocí **Ctrl + kolečko myši** nad osou. Kliknutí na procenta vrátí měřítko na 100 %.
- Větší karty Todoistu na časové ose ukazují projekt, sekci a štítky podle dostupného místa. Úplné údaje jsou v detailu a v nápovědě po najetí na kartu.
- Přetáhněte kartu na jiné datum v měsíci nebo na nový čas v denním, třídenním a týdenním přehledu. V měsíci se zvýrazní cílový den a zůstane původní čas. Na časové ose náhled ukazuje cílové místo a čas zarovnaný na čtvrthodinu. U opakované položky se přesune konkrétní výskyt.
- Délku úkolu s konkrétním časem změníte tažením za úchyt u spodního okraje v krocích po pěti minutách. Během tahu vidíte nový konec. Klávesou **Esc** změnu zrušíte.
- Jednorázový úkol Todoistu rozdělíte přes **Přidat pracovní blok** v detailu nebo v nabídce pravého tlačítka. ToDoCal převezme případný původní čas do prvního bloku. Každý blok má vlastní datum, čas a délku a lze ho přesunout, upravit nebo odebrat. Bloky se ukládají do ToDoCal na tomto počítači. Fajfka na kartě dokončí celý úkol.
- Rozbalením **Google Kalendář** nebo **Todoist** vlevo zobrazíte volby jednotlivých kalendářů a projektů. Výběr se ukládá v ToDoCal a používá se i v denním přehledu u hodin.
- V levém panelu u **Uložených pohledů** klikněte na **+** a pojmenujte aktuální výběr. Pohled si zapamatuje kalendáře, projekty a zobrazení dokončených úkolů. Kliknutím na jeho název výběr obnovíte. Nabídka **⋯** umožňuje pohled aktualizovat, přejmenovat nebo odebrat.
- Kliknutí na ikonu ToDoCal u hodin otevře dnešní přehled. Šipky posouvají datum po jednom dni. Pokud je ikona skrytá, je v nabídce dalších ikon oznamovací oblasti Windows.
- **Ctrl + Alt + T** otevře rychlé přidání úkolu i v jiné aplikaci, pokud zkratku už nepoužívá jiný program. Stejná akce je v nabídce ikony ToDoCal u hodin.
- V přehledu u hodin přidáte položku do Todoistu pomocí **+ Úkol**. Vyberte projekt a případně datum. Tlačítko **Vybraný den** doplní datum z otevřeného přehledu. Úkol s prázdným termínem najdete v panelu **Plánování úkolů → Bez termínu**.
- Odškrtnutím barevného políčka dokončíte úkol v Todoistu. Barvy označují priority P1 až P4 od červené přes oranžovou a modrou po šedou. U každého úkolu v denním přehledu je název projektu. Dnešní přehled zahrnuje i otevřené úkoly po termínu.
- Detail úkolu ukazuje jeho podúkoly z Todoistu a počet dokončených. Podúkol můžete dokončit samostatně přímo z detailu.
- Dokončené úkoly mají v denním, třídenním, týdenním i měsíčním kalendáři fajfku a tlumenou kartu. Zobrazení přepnete v **Nastavení → Plánování**. Jednotlivé výskyty opakovaných úkolů dokončené v ToDoCal se ukládají do místní historie.
- Kliknutím na fajfku u hotového úkolu nebo přes **Vrátit mezi aktivní** v detailu úkol znovu otevřete v Todoistu. Pokud hotový úkol v aktuálním přehledu není vidět, poslední změnu můžete vrátit tlačítkem **Vrátit dokončení**. U opakovaného úkolu lze vrátit poslední výskyt dokončený v aktuálním spuštění ToDoCal, dokud jeho další termín zůstává stejný.
- Tlačítko **Plánování úkolů** pod hlavním přehledem vysune zprava panel se záložkami **Bez termínu**, **Bez času** a **Po termínu**. V záložce **Bez času** najdete dnešní a budoucí úkoly s termínem bez hodiny. Úkoly z dřívějších dnů jsou v záložce **Po termínu**. Přetažením na časovou osu nastavíte datum i čas, přetažením do měsíce změníte datum. Úkoly s datem bez času se v denním přehledu zobrazí nad časovou osou.
- V plánovacím panelu klikněte na **Vybrat více**, označte úkoly a přes **Přesunout** vyberte společné datum nebo cílový projekt a sekci.
- Plánovací panel umí úkoly řadit podle data, priority nebo délky a seskupovat podle projektu. Volby se ukládají.
- Zavřením hlavního okna zůstane aplikace u hodin. Úplně ji ukončíte pravým kliknutím na ikonu a volbou **Ukončit ToDoCal**.

## Připojení účtů

### Google Kalendář

Pokud verze obsahuje konfiguraci OAuth vydavatele, v ToDoCal klikněte na **Připojení účtů → Přihlásit přes Google**. V prohlížeči vyberte účet, povolte čtení kalendářů a událostí a vraťte se do aplikace.

Verzi bez přibalené konfigurace lze připojit pomocí vlastního klienta:

1. V [Google Cloud Console](https://console.cloud.google.com/) vytvořte nebo vyberte vlastní projekt a povolte [Google Calendar API](https://console.cloud.google.com/apis/library/calendar-json.googleapis.com).
2. V Google Auth Platform nastavte údaje aplikace a publikum. Pokud projekt používá režim testování, přidejte svůj účet do testovacích uživatelů. U externí aplikace v testovacím režimu Google obvykle vyžaduje nové přihlášení po sedmi dnech. [Podmínky platnosti tokenů](https://developers.google.com/identity/protocols/oauth2#expiration)
3. V sekci [Clients](https://console.cloud.google.com/auth/clients) vytvořte klienta OAuth 2.0 typu **Desktop app** a stáhněte jeho konfigurační soubor JSON.
4. V ToDoCal otevřete **Připojení účtů → Vybrat soubor JSON**. Vyberte stažený soubor a dokončete přihlášení v prohlížeči.

Při prvním připojení se ToDoCal řídí viditelností kalendářů v Google Kalendáři. Výběr pak můžete změnit v levém panelu ToDoCal. Přístup můžete odebrat v [nastavení účtu Google](https://myaccount.google.com/connections).

Pro vytváření, přesouvání a úpravy událostí zvolte **Nastavení → Připojení účtů → Povolit úpravy**. Google zobrazí nový souhlas. ToDoCal k zápisu potřebuje také vaše oprávnění upravovat události v konkrétním kalendáři.

#### Sestavení s tlačítkem Přihlásit přes Google

Vydavatel vytvoří klienta typu **Desktop app** jednou a při sestavení použije jeho soubor JSON. Do spustitelného souboru se přibalí identita desktopového klienta. Přihlášení jednotlivých uživatelů probíhá až při spuštění aplikace na jejich počítačích.

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:GoogleOAuthClientFile="C:/cesta/client_secret.json" -o dist
```

V Google Auth Platform aplikace žádá `https://www.googleapis.com/auth/calendar.calendarlist.readonly` a buď `https://www.googleapis.com/auth/calendar.events.readonly` pro čtení, nebo `https://www.googleapis.com/auth/calendar.events` po výběru **Povolit úpravy**. Pro veřejnou distribuci nastavte publikum a dokončete ověření Googlu, pokud ho projekt vyžaduje. [Ověření aplikací Google OAuth](https://support.google.com/cloud/answer/13463073)

### Todoist

1. Otevřete v Todoistu **Nastavení → Integrace → Vývojář** a zkopírujte osobní API token. [Dokumentace Todoistu](https://developer.todoist.com/)
2. V ToDoCal otevřete **Připojení účtů**, vložte token a klikněte na **Připojit Todoist**.

Přístupové údaje se ukládají do Správce přihlašovacích údajů Windows pro aktuálního uživatele. Kalendář a otevřené úkoly zůstávají během běhu v paměti aplikace.
