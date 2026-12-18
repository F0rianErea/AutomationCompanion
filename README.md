# AutomationCompanion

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

AutomationCompanion est un plugin MCP pour les travaux d’automatisation industrielle. Il permet de consulter des projets **Siemens TIA Portal V21**, de rechercher des instruments dans des classeurs **Excel** et d’explorer les raccordements d’un **P&ID** ou **Schéma éléctrique** sous forme d'un graphe et d'une base de connaissance.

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
| `TIA_OPENNESS_WRITE` | La valeur 1 active l’outil de création de blocs SCL. |

## Outils disponibles

### TIA Portal V21

| Outil | Fonction |
| --- | --- |
| `tia_list_sessions` | Liste les instances TIA Portal déjà ouvertes et leurs PID. |
| `tia_list_plcs` | Liste les automates et leurs Software Units standard. |
| `tia_list_objects` | Liste les blocs et les types d’un automate, avec filtres et pagination. |
| `tia_read_object` | Lit un bloc ou un type en source ou en XML SimaticML selon les formats disponibles dans Siemens. |
| `tia_list_library_objects` | Inventorie les types, les versions et les copies maîtres de la bibliothèque globale configurée. |
| `tia_create_scl_block` | Crée un nouveau FB ou FC SCL dans un projet hors ligne lorsque l’écriture est activée. |

Commence par `tia_list_sessions`, puis utilise le PID avec `tia_list_plcs`. Récupère l’identifiant exact du bloc ou du type avec `tia_list_objects` avant de demander sa lecture. Si une source est paginée, poursuis avec `nextOffset` et vérifie que `sha256` reste identique entre les appels.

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

## Écriture SCL

Pour activer l’outil d’écriture en configuration MCP directe, ajoute ces réglages. Si la section env existe déjà, ajoute la variable à la section existante.

```toml
[mcp_servers.tia-openness-direct.env]
TIA_OPENNESS_WRITE = '1'

[mcp_servers.tia-openness-direct.tools.tia_create_scl_block]
approval_mode = 'prompt'
```

Utilise un projet d’essai hors ligne. L’outil exige un FB ou un FC SCL complet, un nom inédit dans la cible et un adressage symbolique. Si la cible est une Software Unit, le bloc doit utiliser l’accès optimisé. TIA valide l’import en transaction. Enregistre le projet depuis TIA pour conserver la modification. Après un appel interrompu, vérifie avec `tia_list_objects` si le bloc a été créé avant de relancer.

## Structure du dépôt

```text
.agents/plugins/marketplace.json   Marketplace Codex de projet
plugins/tia-openness/
  assets/                         Logo du plugin
  bridge/                         Pont C# et projet .NET Framework
  ExcelService/                   Lecture et comparaison des classeurs
  pidService/                     Extraction PDF et requêtes sur le graphe
  server.mjs                      Serveur MCP et déclaration des outils
  mcp.json                        Configuration du serveur pour le plugin
  package-lock.json                Versions des dépendances Node.js
```

Les dépendances installées, les sorties de compilation, les classeurs de travail et les fichiers P&ID de projet restent locaux. Pour partager un exemple, utilise des données fictives ou anonymisées.

## Vérification rapide

Depuis `plugins/tia-openness` :

```powershell
node --check .\server.mjs
node --check .\ExcelService\ExcelService.js
.\.venv\Scripts\python.exe .\pidService\graph.py --help
.\.venv\Scripts\python.exe -m pip check
```

Vérifie ensuite que `hello_world` répond via Code Mode. Pour valider l’accès Siemens sur le poste, ouvre un projet d’essai et appelle `tia_list_sessions` puis `tia_list_plcs`.

