---
name: evaluer-impact-plc
description: Évaluer avant modification les dépendances d’un FB, FC, DB, type ou tag d’un projet TIA Portal avec AutomationCompanion.
---

# Évaluer l’impact d’un changement PLC

- Identifie la CPU, la Software Unit et la cible exacte. Si un nom est ambigu, compare les candidats et leurs dossiers avant de déduire une dépendance.
- Utilise `tia_cross_references` pour les relations `usedBy` et `uses`. Pour les liens d’instance ou les autres relations Siemens, demande `all`. Poursuis la pagination tant que des résultats nécessaires à l’analyse restent à lire.
- Lis les déclarations, les DB et les tags concernés avec `tia_read_object` et `tia_read_db`. Utilise `tia_find_in_code` avec un dossier ou une Software Unit pour compléter une recherche textuelle. Identifie les références confirmées par Siemens et les occurrences textuelles avec leur origine.
- Relève les appelants et leur emplacement, les DB d’instance identifiés, les paramètres d’interface, les valeurs initiales et la rémanence si elles changent. Pour un changement d’E/S, rapproche les adresses des modules de l’inventaire.
- Propose les blocs à ajuster et les essais qui prouvent que les appels restent valides. Une analyse d’impact se termine par le relevé et le plan.
