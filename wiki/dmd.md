# DMD et ZeDMD

MarqueeManager pilote un **DMD physique** (ZeDMD et compatibles) via les DLL privées des dossiers `tools\dmd` et `tools\zedmd`, et utilise `dmdext` uniquement pour transmettre les médias vidéo compatibles.

!!! tip "Fabriquer le DMD"
    Pour construire un DMD à panneaux LED (montage, câblage HUB75, alimentation, flashage ZeDMD), voir [Matériel](materiel.md#construire-un-dmd-zedmd-128-32).

## Activer le DMD

Dans `config.ini`, section `[DMD]` : activation, modèle, résolution et port. Pour un ZeDMD standard :

```ini
[DMD]
Enabled=true
Model=zedmd
Width=128
Height=32
ZeDmdPort=
OptimizeZeDmd=true
```

`ZeDmdPort=` vide laisse l'auto-détection faire son travail ; indiquer `COMx` accélère le démarrage si vous connaissez le port.

## L'optimisation ZeDMD

Quand `OptimizeZeDmd=true`, MarqueeManager prépare le panneau avant de l'ouvrir : lecture du firmware et de la taille, calibration USB/refresh/luminosité si nécessaire, sauvegarde uniquement si un réglage change. Réglages associés :

| Clé | Valeur neutre | Effet |
|---|---|---|
| `Brightness` | `-1` | Ne modifie pas la luminosité du firmware |
| `UsbPackageSize` | `0` | Auto : 512 en 128×32, 1024 en HD |
| `PanelMinRefreshRate` | `0` | Ne modifie pas la fréquence minimale |

## Un rendu net en 128×32

MarqueeManager rend toujours à la résolution `Width`×`Height`. Les médias déjà en 128×32 s'affichent pixel-perfect ; les autres sont redimensionnés en nearest-neighbor (sans flou, mais le natif reste meilleur).

!!! tip "Le meilleur réglage : générer directement au bon format"
    Côté APIExpose, demandez des DMD générés en 128×32 :

    ```text
    global.apiexpose.marquee_manager.dmd_autogen_profile=128x32
    ```

    Après changement de profil, supprimez les anciens `generated-dmd.png` / `generated-system-dmd.png` en 256×64 pour qu'APIExpose les régénère.

## La rotation d'affichage

Le DMD alterne les blocs selon une priorité claire : **notification > défi/leaderboard > timer/score > état RA > `.lay` MAME > média de base**. Un bloc persistant reste lisible au moins 3 secondes (`MinimumBlockDisplayMs=3000`) ; une notification est verrouillée pendant toute sa durée, puis les valeurs persistantes reviennent.

Jusqu'à deux badges de défis/leaderboards actifs se placent à droite du panneau.

## Pinballs : laisser la main

Les pinballs pilotent leur propre DMD. La liste `ActiveSystemsDMD` déclenche le mode « contrôle externe » :

```ini
ActiveSystemsDMD=fpinball,pinballfx,pinballfx2,pinballfx3,pinballfm,vpinball,zaccariapinball
```

Au lancement d'un jeu de ces systèmes, MarqueeManager libère le DMD (et n'arrête que les `dmdext` qu'il a lancés lui-même), puis reprend la main en fin de partie.

## `.lay` MAME

Les vues `.lay` ne libèrent jamais le DMD physique : la vue `DMD_Only` est rendue hors écran puis transmise au DMD comme n'importe quel média. Seule `ActiveSystemsDMD` donne le contrôle externe.

## Médias DMD personnels (2.10.2)

Placez vos fichiers dans le dossier du plugin `RetroBat\plugins\MarqueeManager\media\dmd\user\<système>`.
Utilisez le nom du fichier ROM sans son extension : pour `roms\mame\jackrabt.zip`,
déposez par exemple `media\dmd\user\mame\jackrabt.gif`. Les fichiers 128×32
sont idéaux sur un ZeDMD standard. GIF, MP4, WebM, MKV, AVI, MOV, PNG, JPG et WebP
sont recherchés ; à dossier identique, les animations et vidéos passent avant les images fixes.
Les anciens dossiers `media\dmds\user` sont toujours lus sans migration ni suppression.
Le dossier du système exact passe avant le dossier commun `arcade` et les alias arcade
(comme MAME, FBNeo, FinalBurn et CPS). Les médias système ne sont pas mélangés.

Le DMD privilégie la chaîne configurée et les médias **du jeu** ; si aucun média
dédié n'existe, son marquee, wheel ou logo est recherché, y compris les noms
conventionnels et les médias référencés dans gamelist.xml, dans `roms\<système>\images`. À défaut, le nom sélectionné s'affiche
en texte sur le DMD physique. L'assistant Diagnostic signale aussi les réglages
APIExpose explicitement désactivés dans ES et un profil DMD différent du panneau.

## Économiseur d’écran (2.10.3)

Installez les scripts ES avec le Setup ou install-es-start-hook.bat. Dans **DMD physique**, activez le mode attract, enregistrez puis redémarrez MarqueeManager. Par défaut, il est désactivé. APIExpose peut rester en place.

- **Natif** garde le port ouvert pour les GIF et images PNG/JPG. Placez les fichiers directement dans `media\dmd\attract` ou choisissez un dossier dédié. Ordre aléatoire ou alphabétique, 1 à 3600 secondes par fichier. Un dossier vide laisse la navigation affichée. Désactivez votre ancien lecteur et ses scripts d’arrêt de MarqueeManager.
- **Externe** libère le panneau sans fermer MarqueeManager. Votre script doit lancer le lecteur en arrière-plan après apparition de `emulationstation\.emulationstation\scripts\MarqueeManager.attract.ready` (attente limitée et asynchrone pour ne pas bloquer ES). À la disparition de ce témoin, arrêtez votre lecteur et libérez le port. Le logo matériel peut réapparaître à la réouverture.

Les scripts screensaver-start et screensaver-stop gèrent le fichier MarqueeManager.attract. Ne modifiez pas les scripts APIExpose. Les anciens GIF restent dans leur dossier d’origine.
