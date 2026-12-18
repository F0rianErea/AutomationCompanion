# AutomationCompanion

**Version 0.8.8 · TIA Portal V21**

[Français](README_FR.md) · [English](README_EN.md)

## Installer avec un assistant IA

Copie ce prompt dans un assistant qui dispose d’un terminal et d’un accès aux fichiers sur ton poste Windows, par exemple Codex ou Claude Code. Pour Claude Desktop, utilise un assistant local pour préparer la configuration. Le serveur du dépôt utilise le transport local `stdio`. [Documentation Codex](https://learn.chatgpt.com/docs/extend/mcp?surface=cli) · [Claude Code](https://code.claude.com/docs/en/mcp#option-3-add-a-local-stdio-server) · [Claude Desktop](https://modelcontextprotocol.io/docs/develop/connect-local-servers) · [Connexions dans ChatGPT](https://help.openai.com/en/articles/12584461-connecting-custom-mcp-servers-in-chatgpt)

```text
Installe AutomationCompanion sur mon poste Windows et configure-le dans mon client MCP local. Exécute les étapes auxquelles tu as accès.

1. Réutilise mon clone de https://github.com/F0rianErea/AutomationCompanion.git s’il existe. Sinon, clone le dépôt dans un dossier de travail accessible. Lis ce README et suis la section Installation.
2. Vérifie Node.js (22+), puis exécute npm ci dans plugins/tia-openness. Si Python 3.10+ est disponible, crée le venv .venv et installe pidService/requirements.txt. Compile le pont Siemens avec npm run build si TIA Portal V21, les DLL Openness et les outils de compilation .NET sont présents. Poursuis l’installation du serveur si un prérequis facultatif manque.
3. Configure une seule installation. Avec Codex, utilise le plugin local ou l’entrée MCP directe du README. Avec Claude Code ou Claude Desktop, enregistre le serveur MCP local tia-openness en stdio, avec Node.js et le chemin absolu de plugins/tia-openness/server.mjs. Préserve les autres réglages du client et garde l’écriture SCL désactivée.
4. Vérifie la connexion en appelant hello_world. Vérifie le pont avec tia_list_sessions si TIA Portal est ouvert. Indique les étapes réussies, les fonctions qui restent à vérifier et tout redémarrage nécessaire.
5. Si tu n’as pas accès au terminal ou au client MCP local, explique précisément le blocage et donne les commandes adaptées au client. Garde le serveur sur le poste, sans l’exposer sur Internet.
```

<img src="plugins/tia-openness/assets/logo.png" alt="Logo AutomationCompanion" width="96">

AutomationCompanion est un plugin MCP local pour l’ingénierie d’automatisation industrielle : consultation et modification hors ligne de projets **Siemens TIA Portal V21**, matériel PLC/PROFINET et AML, SCL, alarmes, WinCC Unified, listes Excel, P&ID et schémas électriques sous forme de graphe de connaissances.

Le serveur Node.js communique avec Codex via le transport MCP stdio. Il utilise un pont C# pour Siemens Openness, ExcelJS pour les classeurs .xlsx et des scripts Python pour les PDF et les graphes P&ID.

## Prérequis

| Usage | Prérequis |
| --- | --- |
| Serveur MCP et outils Excel | Node.js 22 ou supérieur et npm |
| Extraction PDF et graphe P&ID | Python 3.10 ou supérieur. L’extraction PDF utilise PyMuPDF. |
| Outils Siemens Openness | Windows, TIA Portal V21 avec Openness, un SDK .NET x64 et le Developer Pack .NET Framework 4.8 pour compiler le pont |

Pour les outils Siemens, le compte Windows doit faire partie du groupe local **Siemens TIA Openness**. Lors du premier accès, TIA Portal peut demander d’autoriser le pont.

## Installation

Depuis la racine du dépôt, dans PowerShell :

```powershell
Set-Location .\plugins\tia-openness
npm.cmd ci

# Outils P&ID
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r .\pidService\requirements.txt

# Pont TIA Portal V21
npm.cmd run build
```

Le serveur utilise le Python de `.venv` lorsqu’il existe. La variable `PYTHON_BIN` permet de choisir un autre interpréteur. La compilation du pont Siemens est nécessaire pour les appels TIA.

### Configuration MCP directe dans Codex

Ajoute ce bloc à `config.toml` et adapte les deux chemins à ton clone. Le répertoire `cwd` sert de base pour les chemins relatifs fournis aux outils.

```toml
[mcp_servers.tia-openness-direct]
command = 'node'
args = ['C:\Dev\AutomationCompanion\plugins\tia-openness\server.mjs']
cwd = 'C:\Dev\AutomationCompanion\plugins\tia-openness'
tool_timeout_sec = 100
omit_tools_from = ["direct", "deferred"]
```

Redémarre ton client Codex, puis appelle `hello_world` via Code Mode pour vérifier la connexion. Lance `tia_list_sessions` après avoir ouvert TIA Portal pour vérifier le pont Siemens.

### Installation comme plugin local

Après avoir installé les dépendances et compilé le pont, exécute les commandes suivantes depuis la racine du dépôt.

```powershell
codex plugin marketplace add .
codex plugin add tia-openness@AutomationCompanion
```

Utilise un seul mode d’installation pour éviter les outils en double. Si la copie installée doit utiliser l’environnement Python du clone, configure `PYTHON_BIN` avec le chemin absolu de son exécutable Python.

### Réglages optionnels

Ces variables se configurent dans la section `[mcp_servers.tia-openness-direct.env]` en mode MCP direct ou dans l’environnement du processus qui lance le plugin.

| Variable | Rôle |
| --- | --- |
| `PYTHON_BIN` | Chemin de l’interpréteur Python choisi. Installe les dépendances P&ID avec ce même interpréteur. |
| `TiaApiDir` | Répertoire des DLL Siemens Openness V21 pour une installation personnalisée. Définis-le aussi lors de la compilation du pont. |
| `TIA_BRIDGE_EXE` | Chemin d’un autre exécutable du pont Openness. |
| `TIA_OPENNESS_LIBRARY` | Chemin absolu du fichier .al21 de la bibliothèque globale à inventorier. Pour une archive .zal21, restaure d’abord la bibliothèque dans TIA Portal. |

## Outils disponibles

### TIA Portal V21

Les outils couvrent la consultation et les interventions hors ligne. Les groupes ou outils marqués `*` nécessitent `--write`. Même sans ce mode, certaines opérations génèrent des fichiers locaux (exports, plans, rapports).

| Domaine | Outils MCP | Fonction |
| --- | --- | --- |
| Sessions et diagnostic | `tia_doctor`<br>`tia_list_sessions`<br>`tia_open_project_headless`<br>`tia_close_project_headless` | Détecter TIA, diagnostiquer le pont, ouvrir et fermer un projet sans interface. |
| Inventaire et sources PLC | `tia_list_plcs`<br>`tia_list_objects`<br>`tia_read_object`<br>`tia_read_db`<br>`tia_read_block_interface`<br>`tia_list_technology_objects`<br>`tia_read_technology_object`<br>`tia_list_tag_tables`<br>`tia_list_tags`<br>`tia_list_constants`<br>`tia_list_library_objects` | Lister les PLC, Software Units, blocs, types et membres de DB ; lire interfaces, objets technologiques, tags et constantes. |
| Impact et revue | `tia_cross_references`<br>`tia_find_in_code`<br>`tia_export_review`<br>`tia_preview_scl_import` | Rechercher dans le code, lire les références croisées Siemens, exporter une sélection avec manifeste d’empreintes et prévisualiser les changements SCL. |
| Édition et compilation SCL* | `tia_create_scl_block`<br>`tia_update_scl_block`<br>`tia_backup_scl_block_vci`<br>`tia_compile_scl_block` | Créer ou mettre à jour un FB/FC, sauvegarder via VCI et compiler hors ligne. La mise à jour exige l’empreinte attendue et une sauvegarde. |
| Matériel et AML | `tia_list_devices`<br>`tia_read_device`<br>`tia_search_hardware_catalog`<br>`tia_inspect_aml`<br>`tia_export_aml`<br>`tia_preview_plc_station` | Examiner les équipements, plages d’E/S, interfaces réseau, références catalogue, structure AML et plans de station ; exporter en AML. |
| Configuration matérielle* | `tia_create_project_headless`<br>`tia_import_aml`<br>`tia_create_plc_station`<br>`tia_connect_profinet_device`<br>`tia_create_plc_tag_table`<br>`tia_repair_disconnected_et200sp`<br>`tia_compile_plc_station` | Créer un projet sans interface ou une station PLC, importer AML, raccorder des équipements PROFINET, créer des tables de tags, réparer/réadresser les configurations ET200SP IM 155-6 PN BA prises en charge et compiler la station. |
| Commentaires de tags PLC* | `tia_update_plc_tag_comments`<br>`tia_import_plc_tag_comments_from_excel` | Mettre à jour les commentaires existants ou importer les descriptions par adresse API depuis des onglets Excel sélectionnés, avec validation et relecture. |
| Consultation WinCC | `tia_list_hmi_devices`<br>`tia_list_hmi_connections`<br>`tia_list_hmi_tag_tables`<br>`tia_list_hmi_tags`<br>`tia_list_hmi_screens`<br>`tia_read_hmi_screen`<br>`tia_read_hmi_script` | Lire équipements, connexions, tags, écrans et scripts d’événement Unified ; pour WinCC classique, lecture des écrans en XML lorsque prise en charge. |
| Édition WinCC Unified* | `tia_write_hmi_screen`<br>`tia_write_hmi_tag`<br>`tia_write_hmi_script` | Créer ou modifier les éléments d’écran pris en charge (textes, boutons, champs de sortie), tags et JavaScript d’événements d’écran/bouton. |
| Tables de visualisation | `tia_list_watch_tables`<br>`tia_read_watch_table`<br>`tia_export_watch_table`<br>`tia_preview_watch_table_import`<br>`tia_create_watch_table`*<br>`tia_import_watch_table`* | Lister, lire, exporter et prévisualiser les tables hors ligne ; création/import en mode écriture uniquement. Pas de surveillance ni de forçage en ligne. |
| Ingénierie des alarmes | `tia_list_alarms`<br>`tia_draft_alarm`<br>`tia_validate_alarm`<br>`tia_preview_alarm`<br>`tia_create_alarm_plan`<br>`tia_report_alarm_plan` | Inventorier, rédiger, valider et prévisualiser les textes d’alarmes PLC existantes avec paramètres typés, langues, codes et valeurs d’essai ; préparer et contrôler un plan par lot. |
| Modification des alarmes* | `tia_apply_alarm`<br>`tia_resume_alarm_plan` | Appliquer les textes révisés aux instances existantes ou reprendre un lot validé sur une copie ; sauvegarder en XLSX et vérifier. Ne crée pas de déclencheurs d’alarme. |

Commence par `hello_world` puis `tia_doctor` et `tia_list_sessions`. Utilise le PID de la bonne session, le projet et les identifiants retournés par les outils d’inventaire. Pour les sources paginées, poursuis avec `nextOffset` et contrôle la stabilité de `sha256`.

### Excel

| Outil | Fonction |
| --- | --- |
| `describe_sheet` | Repère la plage utilisée, les en-têtes, les unités et les tableaux d’une feuille. |
| `search_rows` | Recherche une valeur dans une colonne, en mode exact ou contains, avec pagination. |
| `lookup_rows` | Recherche plusieurs valeurs exactes et signale les absences et les doublons. |
| `compare_tables` | Compare deux feuilles ou classeurs par colonne clé. Signale les ajouts, les suppressions et les changements de valeurs. |
| `get_instrument` | Retrouve un instrument par son repère dans la LCA, puis recherche les paramètres correspondant à son type dans la LP. |

Pour `get_instrument`, fournis `repere` et deux sources `lca` et `lp`, chacune avec `filePath` et, si nécessaire, `sheet` et `headerRow`. La recherche utilise par défaut les colonnes Repère et Type capteur. Les champs `repereColumn` et `typeColumn` permettent d’adapter les noms aux classeurs.

```json
{
  "repere": "PT101",
  "lca": { "filePath": "C:/Donnees/LCA.xlsx", "sheet": "Instruments" },
  "lp": { "filePath": "C:/Donnees/LP.xlsx", "sheet": "Paramètres" }
}
```

Le [catalogue Excel](Catalogue_fonctions_MCP_Excel.pdf) recense aussi des fonctions envisagées. Le tableau ci-dessus liste les fonctions Excel actuellement exposées par le serveur.

### P&ID

| Outil | Fonction |
| --- | --- |
| `extraire_vecteurs_pdf` | Extrait les tracés vectoriels et les textes d’un PDF vers un fichier JSON. |
| `construire_graph_connaissance` | Construit le graphe à partir du JSON vectoriel et d’un fichier de repérage des composants, ports et raccordements. |
| `recuperer_donnees_graph` | Recherche un composant par repère ou identifiant exact. |
| `recuperer_voisins_graph` | Renvoie les voisins directs d’un composant et leurs relations. |
| `recuperer_chemin_graph` | Recherche le chemin de raccordement le plus court entre deux composants. |
| `recuperer_connexions_graph` | Suit les jonctions et présente les connexions par port et par réseau. |

Exécute d’abord `extraire_vecteurs_pdf` avec `pdfPath` et `outputPath`. Pour construire le graphe, fournis ensuite `vectorsPath`, `configPath` et `outputPath`. Le fichier `configPath` contient `schema_version` (actuellement `1`), `scope`, `nodes` et `routes`. Chaque nœud indique au minimum `id`, `kind`, `page` (numéro de folio) et `ports`. Chaque route indique son `id` et relie deux couples `[id, port]` via `from` et `to`. Elle contient aussi `network`, `page`, deux points (`from_point` et `to_point`), un corridor `bbox` et un `style` de trait (`rgb` et `width_pt`). Les coordonnées sont exprimées en points PDF. Pour interroger le résultat, utilise le chemin du graphe avec `graphPath` et le repère avec `tag`.

Les recherches de voisinage, de chemin et de connexions acceptent un filtre `network`. Le chemin exige aussi `target`. L’outil de connexions accepte un filtre `port`.

## Skills et workflows guidés

Les skills donnent à l’assistant des procédures, contrôles et critères de vérification ; elles ne sont pas des outils MCP supplémentaires.

| Skill | Usage |
| --- | --- |
| [diagnostiquer-tia-openness](plugins/tia-openness/skills/diagnostiquer-tia-openness/SKILL.md) | Diagnostiquer le pont et les outils exposés. |
| [modifier-scl-tia](plugins/tia-openness/skills/modifier-scl-tia/SKILL.md) | Prévisualiser, sauvegarder, modifier, compiler et relire le SCL. |
| [evaluer-impact-plc](plugins/tia-openness/skills/evaluer-impact-plc/SKILL.md) | Évaluer les dépendances et appelants concernés. |
| [revoir-modification-plc](plugins/tia-openness/skills/revoir-modification-plc/SKILL.md) | Revoir les exports, différences et preuves. |
| [verifier-intervention-tia](plugins/tia-openness/skills/verifier-intervention-tia/SKILL.md) | Vérifier le périmètre et les résultats réels d’une intervention. |
| [tester-logique-plc](plugins/tia-openness/skills/tester-logique-plc/SKILL.md) | Définir des cas de test unitaires/non-régression et utiliser un bloc de test avec PLCSIM compatible si disponible. |
| [integrer-station-et200sp](plugins/tia-openness/skills/integrer-station-et200sp/SKILL.md) | Valider l’adressage, intégrer le matériel et importer les descriptions d’E/S depuis Excel. |
| [executer-plan-alarmes-tia](plugins/tia-openness/skills/executer-plan-alarmes-tia/SKILL.md) | Préparer, reprendre et vérifier les lots de textes d’alarmes sur une copie. |
| [concevoir-projet-tia-depuis-pid](plugins/tia-openness/skills/concevoir-projet-tia-depuis-pid/SKILL.md) | Planifier un projet TIA depuis les P&ID et dossiers d’ingénierie ; valider l’AML avant la réalisation PLC et IHM. |
| [lire-projet-see-electrical](plugins/tia-openness/skills/lire-projet-see-electrical/lire-projet-see-electrical/SKILL.md) | Lire les exports SQLite stables SEE Electrical Expert sans modifier la source ; extraire folios, nomenclature, borniers, E/S et graphes. |

La skill SEE Electrical utilise un script Python 3.9+ autonome en lecture seule ; elle n’édite ni le projet SEE ni le câblage. Les essais PLCSIM nécessitent un environnement compatible et une exécution réelle avant de déclarer les assertions réussies.

## Modes d’accès et sécurité

Le serveur direct fonctionne sans outils de modification TIA par défaut. Pour les activer, ajoute `--write` aux arguments du serveur :

```toml
[mcp_servers.tia-openness-direct]
command = 'node'
args = ['C:\Dev\AutomationCompanion\plugins\tia-openness\server.mjs', '--write']
cwd = 'C:\Dev\AutomationCompanion\plugins\tia-openness'
tool_timeout_sec = 180
```

**Important :** le manifeste du plugin local `mcp.json` de la version 0.8.8 contient déjà `--write`. Pour une installation en lecture seule, privilégie la configuration MCP directe sans cet argument. La variable historique `TIA_OPENNESS_WRITE` n'est plus utilisée par le serveur actuel. Les autorisations du client et de TIA restent applicables.

- Travaille sur une copie identifiée du projet TIA hors ligne, jamais sur une installation en production.
- Valide le plan et les références avant une modification matérielle, SCL, WinCC ou d’alarmes. Les fonctions de prévisualisation ne remplacent pas la compilation Siemens.
- Pour SCL, utilise la source complète d’un FB/FC, l’identifiant exact, une empreinte actuelle et une sauvegarde VCI pour une mise à jour ; dans une Software Unit, utilise l’accès optimisé.
- Pour les alarmes, conserve les déclencheurs et champs existants ; vérifie les codes, langues et sauvegardes. Le plan de lot peut sauvegarder la copie progressivement.
- Enregistre explicitement les changements lorsque l’outil ne le fait pas ; utilise `tia_close_project_headless` avec `save: true` pour une session gérée par le pont, puis rouvre et relis. Après interruption, vérifie l’état avant toute reprise.
- Aucun téléchargement sur CPU, forçage en ligne ni validation de sécurité n'est fourni par ces outils MCP.

## Structure du dépôt

```text
.agents/plugins/marketplace.json   Marketplace Codex de projet
plugins/tia-openness/
  assets/                         Logo du plugin
  bridge/                         Pont C# et projet .NET Framework
  ExcelService/                   Lecture et comparaison des classeurs
  pidService/                     Extraction PDF et requêtes sur le graphe
  skills/                         Workflows d’ingénierie guidés
  tests/                          Tests Node.js et campagnes TIA sur copie
  scl-validation.mjs              Validation locale des sources SCL
  alarm-authoring.mjs             Rédaction et validation des textes d’alarmes
  alarm-plan.mjs                  Exécution et vérification des plans d’alarmes
  server.mjs                      Serveur MCP et déclaration des outils
  mcp.json                        Configuration du serveur pour le plugin
  package-lock.json                Versions des dépendances Node.js
```

Les dépendances installées, les sorties de compilation, les classeurs de travail et les fichiers P&ID de projet restent locaux. Pour partager un exemple, utilise des données fictives ou anonymisées.

## Vérification rapide

Depuis `plugins/tia-openness` :

```powershell
npm.cmd test
node --check .\server.mjs
node --check .\ExcelService\ExcelService.js
.\.venv\Scripts\python.exe .\pidService\graph.py --help
.\.venv\Scripts\python.exe -m pip check
```

Vérifie ensuite que `hello_world` répond via Code Mode. Pour valider l’accès Siemens sur le poste, ouvre un projet d’essai et appelle `tia_list_sessions` puis `tia_list_plcs`.


Les tests locaux (npm.cmd test) ne lancent pas TIA. Les campagnes test:integration, test:review et test:alarm-plan sont distinctes et nécessitent une copie de projet adaptée ; voir [les scénarios de test](plugins/tia-openness/tests/README.md). Ne confonds pas tests du plugin, compilation Siemens et exécution réelle sur PLCSIM.
