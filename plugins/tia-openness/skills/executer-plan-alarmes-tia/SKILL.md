---
name: executer-plan-alarmes-tia
description: Préparer, reprendre ou vérifier un lot de modifications des textes d’alarmes PLC sur une copie TIA Portal avec AutomationCompanion.
---

# Exécuter un plan d’alarmes TIA

- Identifie le chemin de la copie, son PID et la CPU via `tia_open_project_headless` et `tia_list_plcs`. Repère chaque instance avec `tia_list_alarms` et le code interne attendu.
- Prépare le lot avec `tia_create_alarm_plan`. Conserve le chemin du dossier et l’empreinte du plan. Ce produit contient les textes avant et après ainsi que la cible exacte.
- Sur une demande d’écriture, lance `tia_resume_alarm_plan` par tranches bornées. L’outil sauvegarde le classeur Siemens de chaque tentative et enregistre chaque changement confirmé sur la copie.
- Après une interruption, rouvre la même copie et réutilise le même dossier de plan. Si un texte ou une empreinte diverge, relis la ligne et présente le conflit. Une nouvelle rédaction se prépare avec un nouveau plan.
- Pour prouver la persistance, ferme la session puis rouvre la copie avec `tia_close_project_headless` et `tia_open_project_headless`. Appelle `tia_report_alarm_plan` et rapporte les compteurs, le chemin du rapport, les sauvegardes et les contrôles réellement réalisés.

