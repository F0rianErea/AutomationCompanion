---
name: diagnostiquer-tia-openness
description: Diagnostiquer un échec MCP, bridge ou TIA Openness, ou expliquer un écart de configuration d’un objet technologique, à partir de faits reproductibles.
---

# Diagnostiquer AutomationCompanion

- Reproduis le symptôme avec l’appel de lecture le plus ciblé possible. Capture l’opération, le PID, le projet, la CPU, l’identifiant de l’objet et le message exact. Garde les identifiants utiles et omets les données sensibles inutiles aux diagnostics.
- Sépare les couches. Vérifie la présence de l’outil et sa configuration MCP. Puis vérifie la session, l’attachement et l’éventuelle demande d’accès Openness. Enfin, teste l’accès au projet, à l’objet et à son service Siemens.
- Pour un axe, compare le raccordement donné par `tia_read_technology_object` avec `tia_list_devices` et `tia_read_device`. Rapproche le chemin du module, la station, le télégramme et les adresses. L’adresse Motion Control brute est en bits. Privilégie `inputLocation` et `outputLocation` pour la comparer aux débuts en octets de l’inventaire.
- Si l’export XML échoue pour un bloc incohérent, cherche la donnée via une lecture directe des membres, paramètres ou connexions si elle est disponible. Présente la compilation comme une étape distincte si elle doit être exécutée.
- Une fois la cause établie, applique la correction minimale dans le périmètre autorisé. Rejoue l’appel initial et décris le résultat observé, ou le blocage exact qui subsiste.
