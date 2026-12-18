# Questionnaire de cadrage du projet TIA

Préremplis les réponses à partir du chat, du P&ID, des cartouches, des documents projet et de la configuration TIA disponible. Pour chaque réponse qui engage la conception, note la source ou la décision utilisateur. Présente les contradictions avec les sources en cause et une proposition quand elle peut être formulée. Traite les questions par jalon, en commençant par celles qui changent le périmètre. Une information manquante bloque seulement l’action qui en dépend.

## Identifier le projet et les livrables

1. Quel est le nom officiel du projet, son numéro d’affaire et son indice de révision ? Quel nom utiliser pour le fichier ou l’archive TIA si ce nom diffère ?
2. Quel est le client, le site et le nom de l’installation ou de la machine ? Qui valide la configuration matérielle et qui valide les fonctions métier ?
3. Quelle est la description du procédé ou de la machine en quelques phrases ? Quelles chambres, zones, machines et interfaces externes sont dans le périmètre ? Où s’arrêtent les responsabilités du projet ?
4. Le travail part-il d’un projet TIA existant, d’un modèle ou d’un projet vierge ? Quel fichier de référence, quelle version TIA/WinCC et quel emplacement pour la copie de travail et les livrables ?
5. Quelles révisions font foi pour le PID, le schéma électrique, la FDS, l’architecture réseau, les E/S et les paramètres ? Si des documents divergent, quelle source ou quelle personne tranche le point ?
6. Quels livrables attend-on à ce stade ? Confirmer le périmètre du plan, de l’AML, de la nomenclature, de la liste d’E/S, des sources PLC, de l’IHM et des essais.

## Préparer puis valider l’architecture et l’AML

7. Combien de chambres et de stations faut-il créer, et quels sont leurs repères et emplacements ? Confirmer l’emplacement de la CPU et le standard IM155 prévu par chambre. Quelles références, familles ou réserves sont imposées ?
8. Quelles fonctions standard, motion et de sécurité conditionnent le choix de la CPU et la répartition des modules ? Quelle référence et quel firmware faut-il reprendre ou faire valider ? Pour les fonctions de sécurité, quelle spécification approuvée et quel interlocuteur font foi ?
9. Quels appareils communiquent avec le PLC, avec quel protocole et sur quel réseau ? Quelles interfaces sont déjà imposées, et qui valide les noms PROFINET, l’adressage IP et les éventuelles cartes de communication ?
10. Quels types et volumes d’E/S sont connus par chambre, avec quelles réserves ? Pour les signaux incertains, quelle source confirme le raccordement, le type et l’affectation aux modules ?
11. Quel dossier et quel nom utiliser pour l’AML et ses pièces associées ? Qui approuve la version identifiée par son empreinte ? L’approbation est recueillie après présentation de l’export matériel, avant le lot E/S et code.

## Préparer les fonctions PLC et WinCC

12. Quelles conventions faut-il respecter pour les symboles, Software Units, blocs, DB, objets technologiques et bibliothèques ? Quels blocs ou équipements types faut-il réutiliser ?
13. Pour chaque famille de sondes, où sont définis les unités, plages, diagnostics, seuils et paramètres éditables ? Pour les vannes et ventilateurs, quels retours, modes, permissifs et comportements sur défaut sont approuvés ? Qui peut commander en manuel et dans quels modes ?
14. Pour chaque boucle de pression, quels sont la mesure, la consigne et l’actionneur modulant retenus ? À quelle fiche de fonctionnement se référer pour les interactions avec la CTA, les limites et le comportement de repli ?
15. Quelle est la cible WinCC, quelles langues et quelles vues sont requises ? Quels champs et commandes sont éditables selon les profils ? Quelle source de comptes et quelles exigences de journalisation sont prévues ? Consigne la politique et les rôles sans recueillir de mots de passe dans le questionnaire.
16. Quels scénarios doivent être démontrés en simulation ou hors ligne, et quels résultats permettent d’accepter chaque lot ? Quels essais sur installation restent à la charge de l’équipe habilitée ?

Reporte les réponses sous la forme « question, réponse, source, statut, incidence ». Utilise les statuts confirmé, proposé, contradictoire, manquant ou sans objet. Rappelle les décisions ouvertes dans le plan de travail avec leur échéance, puis consigne l’accord sur le plan et celui sur l’AML séparément.
