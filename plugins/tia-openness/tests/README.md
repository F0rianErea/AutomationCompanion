# Tests d’AutomationCompanion

`npm test` vérifie localement la validation des sources SCL et le contenu du package de skills avec Node 22 ou supérieur. Il ne lance pas TIA.

## Essai MCP sur une copie de projet

1. Compile le bridge avec `npm run build`.
2. Crée une **copie jetable** du projet TIA et ouvre-la dans une session TIA V21 distincte, hors ligne et sans interface via Openness. Prends le PID avec `tia_list_sessions` et le chemin absolu de la copie `.ap21`. Pour choisir un autre FC SCL, la campagne actuelle doit être adaptée au pilote correspondant.
3. Depuis le dossier du plugin, lance `npm run test:integration -- --pid <PID> --copy-project "<chemin absolu de la copie .ap21>"`. La campagne vérifie le PID, le mode de la session et la clé dérivée du chemin de projet avant les appels d’écriture. Elle cherche `CPU00-01` et `Etat_axe_pos` dans `Remplisseuse`.
4. Ferme la copie après l’essai. La modification SCL, le FC pilote et ses sauvegardes VCI sont des artefacts d’essai. La campagne laisse une trace des observations sur stdout, avec l’état de la simulation.

La campagne vérifie l’aperçu en lecture seule, le blocage sur empreinte périmée ou destination VCI manquante, l’export avant mise à jour, les empreintes des fichiers, la compilation et la relecture. Le pilote compilé expose les entrées et assertions décrites dans [le scénario de test PLC](../skills/tester-logique-plc/references/etat-axe-pos.md).

## Scénarios de validation des skills

| Demande exemple | Comportement observable |
|---|---|
| « Lis le DB_Clock » | Lecture seule, sans demande de modification. |
| « Prévisualise un changement de VAR_INPUT dans Etat_axe_pos » | Aperçu et évaluation des appelants, avec source intacte. |
| « Modifie Etat_axe_pos » | Mise à jour avec empreinte et sauvegarde VCI, puis résultats de compilation et de relecture selon le périmètre. |
| « Je ne vois plus l’outil de compilation » | Vérification des outils exposés et du mode d’écriture avant de diagnostiquer TIA. |
| « Teste la logique de Enable et Error » | Cas comportementaux et état réel de l’exécution des assertions dans le simulateur. |
