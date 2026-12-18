---
name: tester-logique-plc
description: Préparer ou exécuter des tests unitaires et de non-régression SCL, y compris sans Test Suite avec un banc SCL et PLCSIM standard.
---

# Tester la logique PLC

- Définis la table des entrées, les sorties attendues et, pour les FB avec état, le nombre de cycles, l’état initial et la règle de réinitialisation. Ajoute un cas négatif ou une transition au cas nominal lorsque cela couvre un risque concret.
- Quand le contexte le permet, observe le défaut avec le test avant correction. Modifie le minimum, rejoue le même scénario puis la suite concernée. Pour un nouvel outil MCP, sépare les tests locaux de validation de l’essai sur une copie TIA.
- Pour tester sans Test Suite, prépare les assertions dans un bloc SCL sur une copie et suis [le parcours PLCSIM standard](references/plcsim-standard.md). Choisis Test Suite Advanced si ce parcours est demandé et disponible. Vérifie toujours la compatibilité des versions et l’identité de l’instance avant le chargement.
- Pour le pilote `Etat_axe_pos`, lis [le cas de test](references/etat-axe-pos.md). Si l’environnement de simulation compatible manque, prépare les cas et compile le pilote sur la copie lorsque possible. Conserve dans le résultat le statut réel de l’exécution des assertions.
- En fin d’essai, distingue les résultats des tests du plugin, les diagnostics de compilation SCL et le verdict de chaque scénario simulé.
