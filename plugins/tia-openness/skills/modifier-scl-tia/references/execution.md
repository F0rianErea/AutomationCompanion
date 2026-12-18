# Planifier et exécuter une modification SCL

Pour une intervention large ou dont l’objectif est ambigu, commence par les entrées, les sorties et les scénarios attendus. Identifie la CPU, l’unité, les blocs, l’interface, les appelants, les DB qui en dépendent et les autres objets affectés. Présente les choix qui changent réellement le comportement ou l’étendue des travaux.

Un plan par changement indique la cible exacte, le résultat observable et la vérification. Pour un correctif reproductible, observe d’abord l’échec ou établis l’état initial, puis applique la modification minimale et rejoue le même test. Pour une nouvelle logique, définis d’abord les données et le résultat attendu. Le skill `tester-logique-plc` décrit les niveaux de test.

Exécute le plan dans le même chat si les changements se suivent sur la même CPU ou la même Software Unit. Si l’utilisateur choisit une exécution déléguée et que les sous-tâches sont indépendantes, répartis l’analyse ou les changements sur des copies ou branches distinctes. Fais regrouper les résultats et relis le diff intégré avant de vérifier. Pour le développement du bridge, un worktree Git peut isoler les changements de code. Pour un essai PLC, utilise une copie de projet TIA dont l’identité et le chemin sont vérifiés.

Pendant l’exécution, conserve les hypothèses qui affectent le résultat, les écarts au plan et les preuves de test. Utilise `revoir-modification-plc` pour la revue et `verifier-intervention-tia` pour un contrôle indépendant de l’auteur.
