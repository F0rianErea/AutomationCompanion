# Retour du test CH01

Le skill a été exécuté sur une copie d’essai neuve restaurée depuis l’archive CH01 et ouverte hors interface avec AutomationCompanion 0.8.7 et TIA V21. Le [plan d’adressage complet](exemple-plan-adressage-ch01.json) repose sur l’inventaire initial du projet. Le [rapport de vérification](exemple-rapport-verification-ch01.json) reprend les données relues après sauvegarde et réouverture. Les chemins des fichiers ont été remplacés par des chemins relatifs d’exemple.

| Étape | Résultat observé |
|---|---|
| Adressage | IP `192.168.0.7/24` sur `PN/IE_1`. Une interface et cinq plages proposées, comparées à 27 plages existantes. Aucun conflit détecté dans l’inventaire du projet. |
| Matériel | Station `ET01-01`, IM155 `6ES7 155-6AR01-0AN0`, cinq cartes et module serveur aux emplacements prévus. Import CAx avec un avertissement lié au sous-réseau déjà existant, zéro erreur. |
| Tags et commentaires | 39 tags créés dans `IO_CH01`, puis 39 descriptions importées depuis les cinq feuilles sélectionnées en `fr-FR`. La feuille `FLN01-01` était hors périmètre. |
| Persistance | Une sauvegarde après le lot. Après réouverture, les 39 noms, types, adresses et commentaires concordent, ainsi que les sept équipements et 28 tags initialement présents. |

Le plan conserve l’ordre de câblage approuvé. Le ventilateur `FA01_01` utilise la voie 0 d’`AQ01-01` à `%QW504` même si sa ligne figure après les vannes dans le classeur. La voie d’un signal vient de l’implantation validée.

Le raccordement au système IO de la CPU était hors du test. Le rapport enregistre le sous-réseau relu et la liste vide des systèmes IO pour la station. Le bloc `SIWAREX_WP52x_ST` est resté illisible lors de la recherche des références. L’extraction de l’archive a signalé un avertissement d’en-têtes, puis la copie a été ouverte et inventoriée dans TIA.

## Réutiliser les exemples

1. Duplique le plan, remplace l’inventaire initial par celui du projet cible et saisis les cartes, adresses et voies propres à ce projet. Lance le [contrôle d’adressage](adressage.md) avec le plan préparé. Les valeurs CH01 servent d’exemple et nécessitent une nouvelle validation dans un autre projet.
2. Duplique le rapport et renseigne les éléments observés dans TIA. Utilise `tagsCreated`, `commentsImported` et `verifiedAfterReopen` pour séparer les créations, les commentaires modifiés et la relecture. Renseigne `saved` d’après la réponse TIA et laisse le nombre de tags relus à zéro tant que la réouverture n’a pas eu lieu.
3. Rapproche chaque ligne de `tags` de la liste relue par nom, type, adresse et commentaire dans la langue ciblée. Dans `station.ioSystems` et `station.ioConnectionScope`, consigne le rattachement effectivement observé et la portée du contrôle. Note les avertissements ou lectures indisponibles qui ont un effet sur la conclusion.
