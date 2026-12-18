# Schéma SQLite SEE Electrical Expert – lecture uniquement

Schéma observé sur un export natif `.seexpprj` de SEE Electrical Expert V5R2 SP3 (version interne 5250000). Le fichier commence par `SQLite format 3\0`. Les chaînes SEE observées comportent fréquemment des guillemets extérieurs faisant partie de la valeur. Le script les retire pour l'affichage, sans modifier les données ; il préserve espaces internes et préfixes `+-` dans les valeurs retournées.

## Tables

| Table | Clé métier et rôle |
|---|---|
| `SEE_PROJECTS` | ID_PROJECT, PROJECT_NAME, VERSION |
| `SEE_SHEET` | ID_SHEET, NUMBER, ORDER_NUMBER, TYPE ; les titres sont dans les références texte |
| `SEE_TAG` | ID_TAG, TAG, LABEL, TYPE ; peut exister plusieurs fois pour un même repère |
| `SEE_SYMBOL` | ID_SYMBOL, ID_TAG, ID_SHEET, SYMBOL_NAME, FAMILY_NAME, POS_X1/POS_Y1, SIZE_X/SIZE_Y, ANGLE ; occurrence graphique |
| `SEE_ELECTRICAL_POINT` | ID_ELECTRICAL_POINT, ID_SYMBOL, ID_POINT_XY, NAME, VALUE, ID_EQUIPOTENTIAL ; point de connexion |
| `SEE_POINT_XY` | ID_POINT_XY, ID_SHEET, POS_X/POS_Y |
| `SEE_SEGMENT` | ID_SEGMENT, ID_POINT_XY_1, ID_POINT_XY_2, ID_EQUIPOTENTIAL, ID_SHEET ; segment graphique électrique |
| `SEE_EQUIPOTENTIAL` | ID_EQUIPOTENTIAL, ID_TAG, ID_SHEET ; réseau logique |
| `SEE_WIRE` | ID_WIRE, TAG, ID_SYMBOL, ID_EQUIPOTENTIAL, GAUGE, COLOR_CODE |
| `SEE_WIRE_EXTREMITY` | ID_WIRE_EXTREMITY, ID_WIRE, WIRE_SIDE, ID_ELECTRICAL_POINT, ID_TERMINAL, SIDE, CONTACT_NUMBER |
| `SEE_TERMINAL` | ID_TERMINAL, ID_TERMINAL_STRIP, NUMBER, ID_SYMBOL, ID_MULTILEVEL |
| `SEE_TERMINAL_STRIP` | ID_TERMINAL_STRIP, ID_SYMBOL |
| `SEE_EQUIPMENT` | ID_EQUIPMENT, ID_SYMBOL, CODE, CLASS, QUANTITY, LABEL ; une occurrence peut avoir plusieurs références ou lignes vides |
| `SEE_REFERENCE` | ID_REFERENCE, OBJECT_TYPE, ID_OBJECT, NAME, ID_SHEET ; objet référencé |
| `SEE_TEXT_VALUE` | ID_TEXT_VALUE, OBJECT_TYPE, ID_OBJECT, ID_LANGUAGE, VALUE, POS_X/POS_Y ; pour une référence, OBJECT_TYPE=21, ID_OBJECT=ID_REFERENCE |
| `SEE_OFF_PAGE_REFERENCE` | ID_OFF_PAGE_REFERENCE, TAG ; lié via SEE_SYMBOL.ID_OFF_PAGE_REFERENCE |
| `SEE_MASTER_COMPONENT`, `SEE_SLAVE_COMPONENT` | liens maître/esclave entre symboles, non conductifs |
| `SEE_SHUNT`, `SEE_SHUNT_LINK` | associations de shunts ; interprétation de OBJECT_TYPE à confirmer |
| `SEE_DEF_SYMBOL`, `SEE_GRAPHICAL_OBJECT` | géométrie binaire propriétaire ; non décodée ici |

## Jointures

Toujours joindre `ID_PROJECT` en plus de l'ID référencé. Ne jamais relier des éléments en se basant uniquement sur un repère, une référence fabricant ou une coordonnée XY. Utiliser des `LEFT JOIN` lorsqu'un objet peut être absent (par exemple extrémité de fil sans borne).

- Repère : `SEE_SYMBOL.ID_TAG = SEE_TAG.ID_TAG` et `SEE_SYMBOL.ID_SHEET = SEE_SHEET.ID_SHEET`.
- Extrémité : `SEE_WIRE_EXTREMITY.ID_WIRE = SEE_WIRE.ID_WIRE`. Puis `ID_ELECTRICAL_POINT` vers `SEE_ELECTRICAL_POINT`, `ID_SYMBOL` vers `SEE_SYMBOL`, `ID_TAG` vers `SEE_TAG`. Si présent, `ID_TERMINAL` vers `SEE_TERMINAL`, puis `ID_TERMINAL_STRIP` vers `SEE_TERMINAL_STRIP` et son symbole/repère.
- Segment : `ID_POINT_XY_1/2` vers `SEE_POINT_XY` ; ne pas assimiler chaque segment à un fil de câblage.
- Équipotentiel : `ID_EQUIPOTENTIAL` vers `SEE_EQUIPOTENTIAL`, puis `ID_TAG` vers `SEE_TAG`. Ne pas développer automatiquement un équipotentiel en clique de fils.
- Texte d'un symbole : `SEE_REFERENCE.OBJECT_TYPE=16` et `ID_OBJECT=ID_SYMBOL`. Puis `SEE_TEXT_VALUE.OBJECT_TYPE=21` et `ID_OBJECT=ID_REFERENCE`. Garder toutes les langues et valeurs. Les propriétés `ADDRESS`, `CHANNEL`, `NOTE`, `COMMENT1`, `COMMENT2`, `STATION`, `RACK` sont observées dans les cartes PLC. Une adresse comme `%I50.16` est une chaîne SEE, pas une adresse PLC validée.
- Titre du folio : références nommées `$FOLTITRE` reliées par `ID_SHEET` et `ID_OBJECT=ID_SHEET`, puis valeurs texte ; plusieurs valeurs peuvent exister.

## Limites

- Une connexion de fil explicite provient de `SEE_WIRE_EXTREMITY` ; elle n'atteste pas l'état réel du câblage sur machine. Un fil peut avoir une ou plusieurs extrémités manquantes, ou plus de deux entrées ; conserver l'anomalie plutôt que supposer une paire.
- Un bornier peut être multilevel, ponté ou sectionnable. L'association de points à un ID de borne ne prouve pas une continuité interne. Les relations `terminal_candidate` sont seulement des indices à vérifier.
- Les renvois inter-folios, shunts et pontages doivent être étudiés dans leurs tables et validés indépendamment. Les graphes les stockent comme relations de données, pas d'arêtes conductrices implicites.
- Le rendu intégral des symboles n'est pas implémenté ; le format binaire de `SEE_DEF_SYMBOL.BINARY_DATA` et `SEE_GRAPHICAL_OBJECT.BINARY_DATA` reste à décoder.
- Une nomenclature extraite par ligne n'est pas nécessairement dédupliquée ni complète ; inspecter les associations maître/esclave et l'unité de quantité avant agrégation.
- La colonne `SEE_ERROR` représente des diagnostics enregistrés potentiellement anciens. Ce n'est pas un contrôle électrique actualisé.
- Aucun brochage manquant n'est inventé ; aucune validation automate ou sécurité n'est réalisée.
