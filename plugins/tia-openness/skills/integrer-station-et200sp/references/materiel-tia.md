# Matériel TIA et raccordement

## Choisir la voie d’intégration

- Travaille sur une copie de projet complète, dans un dossier distinct. Pour une archive `.zap21`, privilégie la restauration TIA si elle est disponible. Si une extraction est utilisée pour une archive reconnue, extrais dans un dossier neuf et vérifie l’ouverture du `.ap21` ainsi que l’inventaire matériel avant de l’utiliser.
- `tia_create_plc_station` crée une station comportant une CPU PLC. Pour ajouter une tête IM155 à un projet existant, utilise un AML Siemens compatible qui contient la station, sélectionne les références dans le catalogue local lorsque `tia_search_hardware_catalog` est exposé et confirme le matériel relu par TIA.
- Un AML exporté d’une station équivalente est un gabarit. Rapproche chaque numéro d’article et version, l’ordre des modules, le module serveur, le bus adaptateur, les longueurs d’E/S et le réseau avec le plan validé. Limite l’AML au matériel et aux liens nécessaires. Les paramètres électriques des voies et les options de qualité peuvent changer la longueur d’E/S.
- Inspecte le fichier avec `tia_inspect_aml`, puis appelle `tia_import_aml` avec son empreinte sur une copie fraîchement ouverte. Fais l’import avant toute autre écriture du lot car l’outil exige une copie sans modifications en attente. L’import conserve les appareils existants en cas de conflit. Relis la station même si le rapport CAx annonce un succès. Si une tentative d’import modifie la copie et produit une configuration incorrecte, abandonne cette tentative avant sauvegarde et repars d’un état propre pour réimporter. Le partage d’un sous-réseau avec la CPU implique encore un contrôle du système IO.

## PROFINET et reprise

- Si demandé, utilise `tia_connect_profinet_device` avec l’ID de la station, l’ID de la CPU, les noms exacts des interfaces et du système IO. Vérifie le rattachement, l’IP, le masque et les adresses de départ relues. Le masque peut être confirmé par un export ciblé avec `tia_export_aml` si la lecture réseau ne l’expose pas.
- Pour un IM155-6 PN BA existant, `tia_repair_disconnected_et200sp` peut être utile si la commande est réellement exposée. Vérifie son schéma et son périmètre avant appel. Avec plusieurs connecteurs IO, la commande standard et la réparation de la version 0.8.6 refusent le raccordement. Si l’interface n’en expose aucun, vérifie si la réparation prend en charge la reconstruction du matériel concerné.
- Si le projet vient d’être fermé et que TIA le signale encore ouvert, attends que l’ancien PID disparaisse et retente de façon bornée sur le même chemin. Si le verrou persiste, identifie la session propriétaire ou le verrou TIA. Laisse la session intacte si elle appartient à l’utilisateur.
- Si le plugin est installé mais que la commande est absente, compare le chemin du bridge renvoyé par `tia_doctor` à la version attendue et vérifie la liste de commandes du fil. Une version présente dans le cache ne suffit pas à prouver que le fil l’a chargée. L’appel autonome du bridge peut aussi être isolé de la session Windows qui héberge TIA.

## Adresses et classes de signaux

- La désignation d’un module Ethernet dans l’inventaire établit les adresses déclarées dans le projet. Un contrôle hors ligne ne vérifie pas le réseau réel.
- Les données du classeur, notamment les libellés, les légendes, les lignes de réserve et les départs analogiques, doivent être rapprochées des voies et du câblage. Les décomptes ou marqueurs manquants ne remplacent pas la lecture des lignes de signaux. Les plages électriques, canaux de qualité et E/S de sécurité demandent une source appropriée.
- Pour renseigner les commentaires, utilise l’import Excel dédié. L’option de conservation de l’import AML conserve la CPU existante et ne met pas à jour ses commentaires de tags.
