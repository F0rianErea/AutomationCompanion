# Pilote SCL sur Etat_axe_pos

`Etat_axe_pos` reçoit un objet technologique `TO_SpeedAxis` et renvoie un `EtatAxe`. Le pilote extrait les affectations de `Enable` et `Error` dans la région `Status` du FC présent dans la copie. Il remplace la lecture de `Axe.StatusWord` dans ces deux affectations par un `DWord` fourni au pilote. Le pilote compare les deux sorties choisies avec les valeurs attendues et renvoie un booléen.

| Cas | Mot d’état | Enable attendu | Error attendu |
|---|---|---|---|
| Repos | `DW#16#0000_0000` | `FALSE` | `FALSE` |
| Activation seule | `DW#16#0000_0001` | `TRUE` | `FALSE` |
| Erreur seule | `DW#16#0000_0002` | `FALSE` | `TRUE` |
| Activation et erreur | `DW#16#0000_0003` | `TRUE` | `TRUE` |

Sur une copie, appelle le FC pilote depuis un bloc de test cyclique, avec [PLCSIM standard](plcsim-standard.md) ou Test Suite Advanced. Fournis les trois entrées depuis un DB d’essai, exécute un cycle par cas et vérifie que le booléen renvoyé est `TRUE`. Pour contrôler que l’assertion détecte une erreur, inverse une attente sur une exécution de contrôle. Ce pilote couvre les deux affectations indiquées de la région `Status`. Le raccordement au véritable objet technologique et les autres sorties constituent des cas de test intégrés distincts.

La campagne [MCP sur copie TIA](../../../tests/README.md) génère et compile le pilote dans la Software Unit du FC d’origine. L’exécution des quatre assertions requiert une instance de simulation compatible. Pour un test de la logique de production, extrais le décodage dans une FC commune au bloc de production et au banc. Le pilote historique vérifie un extrait compilé. Pour le parcours optionnel avec Test Suite, consulte les prérequis V21. [Prérequis de TIA Portal Test Suite Advanced V21](https://cache.industry.siemens.com/dl/files/056/109990056/att_1348515/v1/TIAPortal_TestSuiteAdvanced_V21_ReadMe.pdf)
