# Contrat des lots et des validations

## Dossier de travail

- Conserve un fichier d’état dans le dossier de travail. Note la copie TIA, les sources et révisions, la phase en cours, les fichiers de sortie, les décisions utilisateur, la prochaine action et les blocages.
- Référence chaque donnée décisive par fichier, folio, section, ligne ou objet TIA. Marque son statut comme confirmé, proposé, contradictoire ou manquant. Regroupe les contradictions avec les options et leur effet.
- Fige une base matérielle à chaque export. Associe la version et l’empreinte AML à la liste E/S, à la topologie réseau et à la validation utilisateur. À la reprise, vérifie le projet, cette base, les objets déjà présents et le journal avant de relancer une écriture.
- Pour chaque lot indique entrées, sorties attendues, résultat MCP, contrôle après écriture et statut. Après une erreur, vérifie l’état réel avant de retenter pour éviter les doublons ou les modifications partielles.
- Fais un point utilisateur à la remise du plan et de l’AML, à la première découverte d’un blocage durable ou d’un changement important, puis à la clôture. Les contrôles et les reprises ordinaires restent autonomes.

## Choisir les sources et contrôles

| Lot | Données à établir | Preuve de fin |
|---|---|---|
| Étude | Nomenclatures par zone, repères, interfaces, fonctions, modes, périmètre et écarts | Tableau des sources et inventaire par chambre, plan soumis |
| Architecture AML | CPU, IM155 par chambre, modules, voies, réserve, références et versions, réseau et communications | Export natif, empreinte et nomenclature concordante, validation utilisateur |
| E/S et tags | Appareil, rack, slot, voie, sens, adresse, propriété bus, bornier, alias, plage, unité et diagnostic selon le signal | Relecture des modules et tags dans TIA, couverture des points validés |
| Code PLC | Mise à l’échelle des sondes, commandes de vannes, auto/manu ventilateurs, permissifs et retours | Sources/version des blocs, compilation, essais de défaut et de modes |
| Boucles | Une fiche par chambre avec variable régulée, source de mesure, actionneur, dépendances, limites et règles de repli | Objet ou instance relu, affectations vérifiées, essais hors ligne et points à valider sur installation |
| WinCC | Paramétrage, lectures de procédé, droits, visibilité des retours et fonctions de connexion | Écrans, tags liés, tests par profil et connexions vérifiées sur la cible disponible |

Une référence constructeur ou une colonne « type E/S » ne prouve ni le câblage, ni l’adresse, ni la plage configurée. Une instruction dans une FDS peut être incomplète, contradictoire ou réservée à un mode. Réconcilie-la avec le schéma, la matrice de modes, les règles d’accès et les fonctions de sécurité approuvées.

## Limites d’AutomationCompanion et solutions de reprise

- Inventorie les outils réellement chargés avant de promettre une écriture. Pour un IM155 déjà implanté sur le sous-réseau de la CPU, utilise `tia_connect_profinet_device` avec les noms exacts des deux interfaces et du système IO existant. Relis le système IO et les adresses de l’appareil avec `tia_read_device`. Pour les E/S d’une CPU existante, utilise `tia_create_plc_tag_table` puis `tia_list_tag_tables` et `tia_list_tags`. Ces deux écritures exigent une copie ouverte par le bridge et une CPU hors ligne. Elles laissent la copie ouverte pour contrôle avant enregistrement.
- Sur une CPU déjà présente, inventorie et réutilise la station au lieu de la recréer pour y ajouter des tags. Pour une CPU nouvelle, laisse les tables du plan de création vides pendant la proposition matérielle. Exporte le projet entier sans identifiant d’appareil. Vérifie dans TIA que la CPU et chacune des stations IM155 sont présentes et raccordées au bon système IO. Relis emplacements, références et adressage, puis rapproche ce relevé du fichier AML. Une empreinte valide et une structure CAEX lisible ne prouvent pas la présence des équipements attendus.
- La lecture d’objets technologiques ne démontre pas la capacité à créer ou à paramétrer une boucle. La création JS d’événement WinCC ne démontre pas la capacité à créer un contrôle de connexion natif, à configurer les utilisateurs, à lier un champ éditable ou à appliquer ses droits. Exige un essai pertinent en copie avant de déclarer ces fonctions réalisées.
- Si un AML doit être réimporté, utilise une copie fraîche compatible avec le mode de conservation des appareils existants. Vérifie le rapport et relis la topologie au lieu de déduire le succès d’une réponse sans exception.
- Pour le SCL, réutilise les workflows du plugin de modification, relecture et test de logique. Contrôle les appels cycliques, les DB d’instance, les types et les liens E/S en plus de la compilation de chaque bloc. Pour les lots longs, mène les lectures documentaires et préparations indépendantes pendant qu’une action attend. La reprise s’appuie sur les fichiers et décisions enregistrés. Pour rendre un lot durable, enregistre la copie lorsque l’autorisation du lot le couvre et vérifie les objets après réouverture.
- L’export AML, la compilation et un essai sur simulation sont des preuves différentes. N’assimile aucune d’elles à une validation du fonctionnement réel du procédé ou des fonctions de sécurité. Garde le travail hors ligne jusqu’à une demande distincte de mise en service.
