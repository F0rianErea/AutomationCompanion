---
name: revoir-modification-plc
description: Relire le diff d’une modification PLC ou SCL pour identifier les défauts, leurs effets et les contrôles manquants avant validation.
---

# Revoir une modification PLC

- Compare la spécification au diff et au bloc exact. Utilise `tia_preview_scl_import` si la source proposée est disponible et `tia_cross_references` pour les dépendances. Vérifie le contrat d’appel, les DB d’instance et le comportement des appelants si l’interface change.
- Repère les changements de type, de valeurs initiales, de rémanence, d’unités, d’adresses d’E/S et de comportement entre cycles. Pour un bloc de commande, vérifie les cas de démarrage, d’acquittement et de perte d’un signal quand le diff les affecte.
- Contrôle la sauvegarde VCI, la compilation et les assertions comportementales pertinentes. Si la revue est déléguée à la demande de l’utilisateur, fournis au relecteur les exigences, le diff et les résultats observés.
- Classe les défauts selon leur impact. Pour chacun, donne un bloc et un emplacement, la condition qui déclenche le défaut et l’effet attendu. Termine par les contrôles non couverts par les preuves disponibles.
