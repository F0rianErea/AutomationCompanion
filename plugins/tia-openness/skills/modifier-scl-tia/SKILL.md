---
name: modifier-scl-tia
description: Créer ou modifier un FB ou FC SCL dans un projet TIA Portal avec AutomationCompanion, de l’aperçu à la compilation et à la relecture.
---

# Modifier un bloc SCL

- Résous la session, le projet, la CPU, la Software Unit et l’identifiant exact avec les outils `tia_list_sessions`, `tia_list_plcs` et `tia_list_objects`. Pour comprendre une modification existante, lis la source avec `tia_read_object` en mode `source` et suis `nextOffset`.
- Cerne le comportement attendu et les points testables. Pour une interface ou plusieurs blocs, consulte les références croisées et lis [le plan d’exécution](references/execution.md). Pour une demande ciblée et claire, une courte liste de contrôles suffit.
- Appelle `tia_preview_scl_import` avec la source complète. Présente la différence de corps ou de déclaration si elle change la portée de l’intervention. Pour une demande d’aperçu, arrête l’exécution après son compte rendu.
- Si l’écriture a été demandée, utilise `tia_create_scl_block` pour une création ou `tia_update_scl_block` avec `expectedSha256` pour un bloc existant. L’outil de mise à jour sauvegarde d’abord le bloc dans le VCI. Retrouve la sauvegarde et son empreinte dans le résultat. Si l’empreinte a changé, relis le bloc et recalcule le diff avant de décider de réessayer.
- Lance `tia_compile_scl_block` hors ligne lorsque la vérification de la modification est dans la demande. Examine `succeeded`, les messages et les compteurs, puis relis la source. Pour un essai d’outillage, utilise une copie de projet. Une sauvegarde de projet ou un téléchargement vers une CPU constitue une opération distincte.
- Indique les étapes que tu as effectivement vérifiées, avec le chemin de sauvegarde VCI et les résultats de compilation ou de simulation disponibles.
