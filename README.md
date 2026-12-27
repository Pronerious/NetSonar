# NetSonar

**Assistente di connessione per Windows.** Analizza la rete del PC, spiega in italiano
comprensibile cosa ha trovato e applica solo le correzioni che servono a quella macchina.

> Il sonar manda impulsi e ascolta l'eco per capire cosa ha davanti.
> NetSonar fa lo stesso con la connessione: invece di applicare valori imparati
> a memoria, manda sonde di dimensione crescente e misura cosa torna indietro.

---

**Su CachyOS e Arch** c'è una versione nativa, con controlli pensati per Linux:

```
cd linux && makepkg -si
```

Installa `netsonar` (interfaccia grafica, Wayland o X11) e `netsonar-cli` (da terminale).
Le correzioni finiscono nel profilo di NetworkManager e in `/etc/sysctl.d/90-netsonar.conf`;
il programma gira sempre da utente normale. Il resto di questa pagina descrive la versione Windows.

---

## Perché esiste

Quasi tutti i programmi che «ottimizzano la rete» applicano la stessa lista di modifiche
a chiunque. Ma la configurazione giusta **dipende dalla linea e dalla scheda**: un valore
perfetto su una connessione è sbagliato su un'altra.

Il caso che ha fatto nascere questo programma: una fibra da 10 Gbit su cui i giochi e la
chat vocale crashavano a intermittenza, mentre ogni test diceva che la linea era perfetta.

La causa era l'**MTU**: la scheda spediva pacchetti da 1500 byte su un percorso che ne
accetta 1492, per via dell'incapsulamento PPPoE. Il traffico TCP si difende da solo —
negozia una dimensione più piccola all'apertura della connessione — e per questo navigare
e scaricare funzionavano. Il traffico UDP non ha questa difesa: i pacchetti pieni dei
giochi e della voce sparivano **senza errore, senza ritrasmissione, senza avviso**.

Un programma che scrivesse `1492` nel codice sbaglierebbe sulla maggior parte dei PC.
NetSonar lo misura.

---

## Cosa fa

### Analisi
Diciassette controlli, di cui dodici generati leggendo quali proprietà avanzate il driver
espone davvero. Su una scheda Realtek ne trova certe, su Intel altre, su un driver generico
Microsoft nessuna — e lo dice invece di fingere.

| Controllo | Cosa verifica |
|---|---|
| **MTU** | Misura il limite reale del percorso con una ricerca binaria di impulsi |
| **Limitatore di Windows** | `NetworkThrottlingIndex`, che taglia la banda quando c'è audio attivo |
| **Algoritmo di Nagle** | L'attesa che accorpa i pacchetti piccoli, dannosa nei giochi |
| **Risparmi energetici scheda** | EEE, Green Ethernet, Gigabit Lite, Power Saving e simili |
| **Latenza scheda** | Interrupt Moderation, RSC, Flow Control |
| **Buffer** | Dimensione delle code di ricezione e trasmissione |
| **Gestione energetica** | Se Windows può spegnere la scheda per risparmiare |
| **Delivery Optimization** | La condivisione degli aggiornamenti, che consuma banda in salita |

### Pannello connessione
Tutto quello che mostra `ipconfig /all`, tradotto per chi non sa leggerlo: produttore,
versione driver, indirizzo fisico, IP, maschera, gateway, DNS riconosciuti per nome
(«1.1.1.1 — Cloudflare»), velocità separata in ricezione e trasmissione.

Permette anche di cambiare IP fisso e server DNS, con una validazione che impedisce di
restare senza rete — controlla persino che indirizzo e gateway siano nella stessa sottorete.

### Qualità
Un voto da A+ a F su quello che conta per giocare: **quanto peggiora la latenza quando la
linea è piena**. Una connessione da un gigabit che sotto carico passa da 10 a 300 ms è
peggiore, per giocare, di una da cento megabit che resta a 12. Vengono valutati anche il
jitter e la perdita di pacchetti; il voto complessivo è il peggiore dei tre.

### Interferenze
Cerca cosa si mette fra il PC e Internet:

- **Ispezione del traffico cifrato.** Alcuni antivirus aprono le connessioni HTTPS, le
  leggono e le richiudono con un certificato proprio. NetSonar lo rileva cercando nell'archivio
  dei certificati attendibili le radici specifiche dei filtri SSL — venti modelli noti, da
  ESET a Kaspersky fino a Fiddler e Burp. Il controllo è sui nomi esatti dei moduli di filtro,
  non sui marchi: cercare «Comodo» o «Symantec» darebbe falsi positivi, perché sono anche
  autorità pubbliche legittime preinstallate da Windows.
- **VPN dimenticate**, che lasciano schede virtuali anche da spente.
- **Doppi filtri di rete**, quando più programmi di sicurezza ispezionano lo stesso traffico
  in cascata.
- **Proxy** configurati e magari dimenticati.

---

## Come si usa

Scarica `NetSonar.exe` dalle [Releases](../../releases) e aprilo. **Non si installa e non
serve il .NET**: è tutto dentro il file.

1. Premi **Analizza la connessione**. Dura circa mezzo minuto e **legge soltanto**: non
   modifica niente e non chiede privilegi di amministratore.
2. Leggi cosa ha trovato.
3. In **Correzioni**, ogni proposta ha una casella, una spiegazione e un'etichetta di rischio.
4. Riavvia il PC. Usa **Riavvia**, non «Arresta il sistema»: con l'avvio rapido di Windows
   attivo, lo spegnimento non reinizializza i driver.

### Si può sempre tornare indietro
Prima di applicare qualsiasi cosa NetSonar scrive un punto di ripristino con i valori
trovati in quel momento, in `%APPDATA%\NetSonar`. Il salvataggio avviene **prima** di
toccare alcunché: anche se il programma venisse chiuso a metà, i valori di partenza sono
già al sicuro.

---

## Compilare

Serve solo l'SDK .NET 8.

```
dotnet build
dotnet publish src\NetSonar.App\NetSonar.App.csproj -c Release -o .
```

Produce un singolo eseguibile autonomo da circa 64 MB: nessuna installazione, nessun
runtime da distribuire.

C'è anche un banco di prova a riga di comando che esercita il motore senza interfaccia:

```
dotnet run --project src\NetSonar.Console
```

---

## Com'è fatto

```
src/
  NetSonar.Comune/        sorgenti condivisi fra Windows e Linux
  NetSonar.Core.Linux/    il motore per Linux
  NetSonar.App.Linux/     interfaccia Avalonia
  NetSonar.Terminale/     netsonar-cli
  NetSonar.Core/          il motore per Windows: nessuna dipendenza dall'interfaccia
    Rilevatori/           un controllo per classe
    Diagnostica/          qualità della linea e interferenze
  NetSonar.App/           interfaccia WPF
  NetSonar.Console/       banco di prova del motore
linux/                    pacchetto per CachyOS e Arch
docs/                     guida per l'utente e documentazione tecnica
strumenti-powershell/     gli script da cui è nato il programma
archivio/                 registri storici del primo intervento manuale
```

Ogni controllo implementa `IRilevatore`: sa analizzare una cosa sola, sa correggerla e sa
annullarla. Aggiungere un'ottimizzazione significa scrivere una classe, nient'altro.

---

## Avvertenze

**SmartScreen.** L'eseguibile non ha una firma digitale, quindi Windows avvisa al primo
avvio: «Ulteriori informazioni» → «Esegui comunque». Una firma costa centinaia di euro
l'anno e serve solo a togliere quell'avviso.

**Falsi positivi antivirus.** NetSonar scrive nel registro, chiama `netsh` e `powercfg` e
legge l'archivio dei certificati. Per un antivirus è il profilo di comportamento di un
malware. Qualche segnalazione è normale per questa categoria di strumenti.

**Cosa non fa.** Non disattiva antivirus né firewall: li segnala e basta. Non tocca le
impostazioni a batteria dei portatili. Non applica modifiche di cui non si possa misurare
l'effetto: metà dei «trucchi per la rete» che girano sui forum non produce alcuna differenza
verificabile, e non sono qui dentro.

---

## Licenza

MIT — vedi [LICENSE](LICENSE).

Di **Pr0n3**.

## Installazione (0.3)

Scarica ed esegui `NetSonar-Setup-0.3.0.exe`: installa in `C:\Program Files\NetSonar`, crea i collegamenti
nel menu Start (e, se vuoi, sul desktop) e registra il programma in **Impostazioni → App**, da dove si disinstalla.
Installazione automatica: `NetSonar-Setup-0.3.0.exe /S [/D=cartella] [/NODESKTOP]`.
La disinstallazione non rimette le impostazioni di rete: per quelle usa prima la pagina **Ripristino**.

Per ricreare l'installatore dai sorgenti (serve .NET SDK 8):

```powershell
powershell -ExecutionPolicy Bypass -File .\crea-installer.ps1
```

Il risultato finisce in `artefatti\` (installatore + versione portatile).

### Novità della 0.3
- **MTU corretto**: la 0.2 leggeva un valore di .NET che resta a 1500 anche quando l'MTU IPv4 è stato
  abbassato, quindi l'MTU risultava sempre «non impostato». Ora si legge l'MTU IPv4 vero (lo stesso di
  `netsh interface ipv4 show subinterfaces`), l'impostazione usa l'indice dell'interfaccia e viene verificata.
  Se l'MTU della scheda è già più basso, la misura lo segnala invece di proporre un valore sbagliato.
- Pagina **Ripristino**: elenca tutti i punti salvati e rimette le voci scelte, senza rifare l'analisi.
- Pagina **Connessione**: cambio di IP (automatico/fisso) e DNS (profili o personalizzati) con verifica
  che Internet risponda e ritorno automatico alla configurazione precedente se non risponde.
- Dettagli di ogni controllo nell'analisi, rianalisi automatica dopo le correzioni, icona, installatore.
