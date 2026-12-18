---
name: verifier-intervention-tia
description: Vérifier une intervention TIA Portal déjà réalisée et rapporter les preuves de sauvegarde, de relecture, de compilation ou de test.
---

# Vérifier une intervention dans TIA

- Identifie la version et le bloc exacts. Pour une modification SCL, relis la source et vérifie le changement attendu ou l’empreinte annoncée. Si une sauvegarde VCI existe, compare le manifeste, le fichier SimaticML et l’empreinte avec l’état avant intervention.
- Si une compilation est demandée et possible hors ligne, compile le bloc ciblé et lis les diagnostics Siemens. Note la cible, la gravité et les compteurs. Si tu disposes seulement d’un état `isConsistent`, indique la portée de cette observation.
- Si un test fonctionnel est demandé, relève les entrées, le nombre de cycles, les attentes et les mesures produites en simulation ou sur machine par le scénario autorisé. Utilise le skill `tester-logique-plc` en simulation.
- Présente séparément la relecture, la compilation et le test de comportement. Pour chaque conclusion, cite un résultat qui l’établit et l’objet concerné.
