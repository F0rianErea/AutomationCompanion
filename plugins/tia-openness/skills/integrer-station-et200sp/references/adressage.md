# Contrôle avant écriture

Le script [verifier_adressage.py](../scripts/verifier_adressage.py) compare les plages matérielles et les IP d’un plan avec les résultats déjà lus dans TIA. Il vérifie aussi que les tags proposés sont contenus dans leurs plages de carte. Il ne se connecte ni à TIA ni au réseau.

```powershell
python <dossier-du-skill>/scripts/verifier_adressage.py <plan.json>
```

Le document JSON contient les champs suivants.

| Champ | Contenu |
|---|---|
| `existingDevices` | Résultats complets de `tia_read_device` pour les appareils à comparer, avec la station CPU existante. Inclure les pages de modules et les interfaces distinctes. |
| `plannedInterfaces` | Une entrée par interface proposée, avec `name`, `cidr` et, si connu, `subnetCidr` du contrôleur. |
| `plannedRanges` | Une entrée par plage proposée, avec `name` correspondant au nom du module, `direction` (`Input` ou `Output`), `startByte` et `lengthBits`. |
| `tags` | Optionnel. Une entrée par tag avec `module`, `name`, `address` TIA et `dataType`. |

Le [plan CH01 complet](exemple-plan-adressage-ch01.json) est directement utilisable avec le script. Il inclut les sept appareils initiaux, les cinq cartes et les 39 tags avec leurs lignes Excel. Remplace ces données par celles du projet cible avant de vérifier un nouveau plan.

Le résultat est JSON. Le code de sortie est `0` si les contrôles passent, `1` si le plan présente un conflit et `2` si le document est invalide. Les plages de diagnostic et les entrées sans plage effective ne consomment pas d’E/S de process dans ce contrôle. Un réadressage du matériel existant exige d’exclure uniquement les plages que le plan remplace. Conserve les autres plages du même appareil dans l’inventaire. Applique la même règle à une interface explicitement réadressée.

Le script ne couvre pas les usages dans le programme, l’unicité des tags déjà présents ni les IP utilisées par des appareils absents du projet. Rapproche les tags et le code via les outils TIA avant validation et signale les portions non lisibles. Vérifie également dans TIA le masque, les options réelles des cartes et les longueurs après import. Détermine le numéro de voie à partir du câblage ou du plan approuvé, y compris si l’ordre diffère de celui des lignes Excel.
