# Journal des versions

Format : [Keep a Changelog](https://keepachangelog.com/fr/1.1.0/) ·
Versionnement : [SemVer 2.0](https://semver.org/lang/fr/) en pré-1.0.

La version courante vit **uniquement** dans `Directory.Build.props`
(`AppVersionMajor` / `AppVersionMinor` / `AppVersionPatch` / `AppVersionStage` / `AppVersionStageNumber`).
Le `versionCode` Android est dérivé automatiquement (`Majeure*10000 + Mineure*100 + Patch`).

| Segment | Quand |
|---|---|
| `0.MINOR.0` | nouvelle fonctionnalité ou changement de comportement |
| `0.x.PATCH` | correction de bug uniquement |
| `-alpha.N` | des fonctionnalités manquent ou n'ont jamais fonctionné |
| `-beta.N` | fonctionnalités présentes, stabilité insuffisante |
| `-rc.N` | candidat à la 1.0 |
| `1.0.0` | jeu de fonctionnalités complet et stable |

---

## [0.10.19-beta.1] - 2026-12-21

Correctifs caméra et retour de zoom. `versionCode` **1019**.

### Corrigé
- Protection des appels Android de zoom et d'encodage vidéo selon la version du système ;
  signalement explicite si le descripteur du fichier vidéo est indisponible.
- Maintien de l'écran actif pendant la capture et affichage cohérent des barres système
  sur Android récent.
- Synchronisation des graduations de zoom et du retour haptique.

---

## [0.10.18-beta.1] - 2026-12-20

Icônes refaites **à l'identique du projet GalliTachymeter**. `versionCode` **1018**.

### Modifié — icônes « legacy », comme le tachymètre
- Abandon de l'icône adaptative (`MauiIcon`, `mipmap-anydpi-v26`, `ForegroundScale`) :
  les icônes sont désormais des bitmaps `ic_launcher.png` en **48 / 72 / 96 / 144 / 192 px**
  dans `Platforms/Android/Resources/mipmap-*` (thème clair) et `mipmap-night-*` (thème
  sombre), référencés par `android:icon="@mipmap/ic_launcher"`.
- C'est exactement la méthode du projet tachymètre : mêmes noms de fichiers, mêmes
  densités, pas d'icône adaptative, pas de `roundIcon`. Le lanceur applique donc le même
  gabarit aux deux thèmes — ce qui supprime l'écart de taille perçu entre clair et sombre.
- `scripts/Generate-Icons.ps1` réécrit : il produit les **10 bitmaps** depuis
  `ico/Ico-Clair.png` et `ico/Ico-Sombre.png` (visuel plein cadre, comme les
  `ic_launcher.png` du tachymètre) et vérifie le résultat.
- `android:roundIcon` retiré du manifeste (le tachymètre n'en a pas).
- `ico/appicon_clair.png` / `ico/appicon_sombre.png` supprimés : les sources sont
  `ico/Ico-Clair.png` / `ico/Ico-Sombre.png`.
- Effet de bord assumé : la maquette Windows utilise l'icône par défaut du modèle WinUI.

---

## [0.10.18-beta.1] - 2026-12-21

Icônes refaites **exactement comme le projet GalliTachymeter** : plus aucune icône
adaptative, uniquement des bitmaps `ic_launcher.png` clair + nuit. `versionCode` **1018**.

### Modifié — méthode d'icônes alignée sur le projet tachymètre
- **Suppression de l'icône adaptative** : plus de `<MauiIcon>`, plus de
  `mipmap-anydpi-v26`, plus de `ForegroundScale` à maintenir. Le rendu ne dépend donc
  plus de la façon dont Resizetizer compose la couche avant.
- `scripts/Generate-Icons.ps1` produit désormais, comme le tachymètre :
  - `Platforms/Android/Resources/mipmap-<densité>/ic_launcher.png` — thème clair,
    depuis `ico/Ico-Clair.png` ;
  - `Platforms/Android/Resources/mipmap-night-<densité>/ic_launcher.png` — thème sombre,
    depuis `ico/Ico-Sombre.png` ;
  - densités **mdpi 48 / hdpi 72 / xhdpi 96 / xxhdpi 144 / xxxhdpi 192 px**, visuel
    plein cadre (le lanceur applique son gabarit aux deux thèmes de la même façon).
- `AndroidManifest.xml` : `android:icon="@mipmap/ic_launcher"`, `android:roundIcon`
  supprimé (le tachymètre n'en a pas).
- Suppression des fichiers intermédiaires `ico/appicon_clair.png` et
  `ico/appicon_sombre.png` : les sources sont `ico/Ico-Clair.png` / `ico/Ico-Sombre.png`.
- Contrôle automatique en fin de script : chaque bitmap produit doit contenir le visuel
  à l'échelle demandée, sinon le script échoue.

### À noter
- La maquette Windows garde l'icône par défaut du modèle WinUI (il n'y a plus de
  `MauiIcon`) ; l'application Android n'est pas concernée.

---

## [0.10.17-beta.1] - 2026-12-20

Icône claire réduite de 6 % : les deux vignettes avaient la **même géométrie**, l'écart
perçu venait du contraste. `versionCode` **1017**.

### Corrigé — icône claire paraissant plus grosse que la sombre
- Mesure des deux fichiers livrés en 0.10.16 : vignette claire **0,94** et vignette
  sombre **0,94** du canevas — géométriquement identiques, comme sur l'écran.
- L'écart est **perceptuel** : la vignette blanche tranche fortement sur l'ardoise, la
  sombre s'y fond ; à taille égale la claire paraît plus grande.
- Deux échelles distinctes, désormais : `-ClairScale` **0,88** (marge d'ardoise visible,
  rendu aligné sur la sombre à l'œil) et `-SombreScale` **0,94** (validée sur l'appareil).

### Modifié — sources et normalisation
- Les sources sont les PNG **déjà détourés** `ico/Ico-Clair.png` / `ico/Ico-Sombre.png`
  (prendre les anciens dans `ico/Old/`). Le script ne détoure plus que si le fichier n'a
  pas de transparence.
- La mise à l'échelle se fait sur le **bbox de la vignette** (pixels opaques) et non sur
  le fichier : deux sources avec des marges internes différentes donnent maintenant
  exactement la même taille d'icône — vérifié : 0,88 (claire) / 0,94 (sombre).

---

## [0.10.16-beta.1] - 2026-12-20

Icône calée sur la taille **mesurée à l'écran**, par comparaison avec l'application
tachymètre installée sur le même appareil. `versionCode` **1016**.

### Corrigé — icône trop petite
- La 0.10.15 plaçait la vignette à 61 % du canevas : mesure sur le lanceur, le visuel
  occupait **111 px** dans une cellule de 176 px (63 %), alors que l'icône de l'app
  tachymètre — même lanceur, même cellule — occupe **165 px (94 %)**. L'icône paraissait
  donc plus petite que les autres.
- `ArtworkScale` passe à **0,94** : la vignette couvre la même surface que celle de
  l'application de référence, avec une fine marge qui évite que le masque rond ne coupe
  net le bord de la vignette.
- La taille reste portée par les fichiers (`ico/appicon_clair.png`,
  `ico/appicon_sombre.png`), pas par un `ForegroundScale` : icône claire, icône sombre et
  icônes de nuit ont la même échelle.

### Méthode
- Contrôle par **mesure de pixels** sur capture d'écran (position et dimension du visuel
  dans la cellule du lanceur), plutôt qu'à l'appréciation visuelle : c'est ce qui a
  permis de trancher entre « trop gros » et « trop petit ».

---

## [0.10.15-beta.1] - 2026-12-20

Taille de l'icône fixée **dans les fichiers** (vignette à 61 % du canevas = zone sûre
Android) et rafraîchissement du lanceur. `versionCode` **1015**.

### Modifié — une seule échelle, portée par les images
- `scripts/Generate-Icons.ps1` remplace `Generate-NightIcons.ps1` : une seule commande
  détoure `ico/clair.png` / `ico/sombre.png`, inscrit la vignette à **61 % du canevas**
  (soit 66 dp sur les 108 dp d'une icône adaptative = « safe zone » officielle d'Android)
  puis régénère les icônes de nuit.
- `ico/appicon_clair.png` et `ico/appicon_sombre.png` contiennent désormais la taille
  finale ; le `<MauiIcon>` ne porte plus de `ForegroundScale`. L'icône claire et l'icône
  sombre ne peuvent donc plus diverger.
- Un seul réglage pour la suite : `-ArtworkScale` (0,61 par défaut ; 0,72 = plein masque,
  0,50 = plus de marge).

### Corrigé — « l'icône ne change jamais »
- Les lanceurs (MagicOS inclus) mettent les icônes en cache après `adb install -r` : les
  ajustements précédents (0,72 puis 0,55) pouvaient ne pas être visibles à l'écran. Après
  installation, forcer le rafraîchissement :
  `adb shell am force-stop com.hihonor.android.launcher` (ou redémarrer l'appareil).

---

## [0.10.14-beta.1] - 2026-12-20

Icône ramenée à des proportions normales : 72 % de la zone visible au lieu de 94 %.
`versionCode` **1014**.

### Corrigé — icône encore trop grosse
- `ForegroundScale` **0,72 → 0,55** : le cadran occupe maintenant **51,5 dp sur les
  72 dp visibles** (72 %) et la vignette 59 dp, laissant ≈ 6 dp de marge de chaque côté.
  À 0,72 l'icône remplissait tout le masque, sans marge visible, contrairement à une
  icône de lanceur standard (comparaison avec l'app tachymètre, même type de source).
- `scripts/Generate-NightIcons.ps1` : valeur par défaut alignée sur 0,55, avec
  avertissement explicite « doit rester identique au `ForegroundScale` du `.csproj` » ;
  les icônes de nuit ont été régénérées à la même échelle.

---

## [0.10.13-beta.1] - 2026-12-20

Icône d'application **différente en mode sombre** : la variante `sombre.png` est enfin
utilisée. `versionCode` **1013**.

### Ajouté — icône de nuit (thème sombre)
- `ico/sombre.png` (détourée : `ico/appicon_sombre.png`) est désormais **utilisée** :
  Android résout une ressource qualifiée `night` quand le système est en thème sombre.
  Le lanceur affiche donc l'icône **sombre** en mode sombre et l'icône **claire** en mode
  clair, sans changer d'`ApplicationId` ni de `versionCode`.
- Nouveau script `scripts/Generate-NightIcons.ps1` : génère
  `Platforms/Android/Resources/mipmap-night-{mdpi…xxxhdpi}/appicon.png`,
  `appicon_round.png` et `appicon_foreground.png` à partir de `ico/appicon_sombre.png`,
  avec les mêmes tailles et le même cadrage que Resizetizer (vignette à 72 % sur fond
  `#455A64`). À relancer après toute modification de l'icône sombre.
- Ces trois fichiers couvrent les deux chemins d'Android : l'icône adaptative
  (`mipmap-anydpi-v26/appicon.xml`, via `appicon_foreground`) et l'icône « legacy »
  d'Android 7 (`appicon.png` / `appicon_round.png`).
- Vérifié dans l'APK : `res/mipmap-night-*-v8/appicon*.png` présents, et l'icône de nuit
  est bien la variante sombre (luminance moyenne 80 contre 116 pour la claire).

### Corrigé — documentation
- L'entrée 0.10.12 affirmait à tort qu'Android ne permet pas d'icône différente selon le
  thème : c'est faux, le qualificatif de ressource `night` le permet (mécanisme déjà
  employé par l'application tachymètre).

---

## [0.10.12-beta.1] - 2026-12-20

Icône d'application enfin correcte : cadrée dans la zone visible d'Android, détourée,
et l'ancienne icône photo est éliminée pour de bon. `versionCode` **1012**.

### Corrigé — icône trop grande, qui « déborde »
- **Cause 1 — aucune mise à l'échelle** : une icône adaptative mesure 108 dp mais le
  lanceur n'affiche que les **72 dp centraux**. L'image occupait 100 % du canevas : le
  cadran était donc rogné sur les bords. `ForegroundScale="0.72"` (vérifié : le cadran
  mesure **67,5 dp** dans la zone visible de 72 dp).
- **Cause 2 — ancienne icône encore active** : `Resources/AppIcon/` (appicon.svg,
  appiconfg.svg, icon.png) restait inclus par les inclusions par défaut de MAUI en plus
  de `ico/clair.png`, d'où l'ancienne icône photo selon le rendu demandé. Le dossier est
  **supprimé** ; `ico/` est désormais la seule source.
- **Cause 3 — fond noir opaque** : `clair.png` / `sombre.png` sont des PNG 24 bits sans
  transparence ; les coins de la vignette ressortaient en noir sur le masque rond du
  lanceur. Détourage (fond noir rendu transparent) vers `ico/appicon_clair.png` et
  `ico/appicon_sombre.png`, seuls fichiers embarqués par `MauiIcon`.
- Fond de l'icône fixé à `#455A64` (ardoise de l'application) au lieu d'une valeur
  héritée.

### À noter — icône de nuit
- Cette version n'embarque que l'icône **claire**. Android permet bien une variante
  « nuit » (qualificatif de ressource `night`) : elle est ajoutée en **0.10.13**.

---

## [0.10.11-beta.1] - 2026-12-20

Le logo ne sert **que d'icône d'application** : il est retiré de la barre de titre, qui
retrouve son libellé + version. `versionCode` **1011**.

### Corrigé — logo affiché à côté du titre
- `Shell.TitleView` (`Views/CameraPage.xaml`) retrouve sa disposition d'origine : nom de
  l'application et version empilés, **sans image**.
- `Delay Cam.csproj` : les entrées `MauiImage` `clair_interface.png` /
  `sombre_interface.png` sont supprimées ; `ico/clair.png` ne sert plus qu'à `MauiIcon`.
  Aucune image n'est donc embarquée en plus pour l'interface.
- `ico/sombre.png` n'est plus référencé par le build (fichier conservé dans le dépôt,
  sans rôle actif).

---

## [0.10.10-beta.1] - 2026-12-20

Nouvelle identité visuelle : icône d'application unifiée et logo dans la barre de
titre, adapté au thème clair / sombre. `versionCode` **1010**.

### Ajouté — identité visuelle
- **Icône d'application** : `ico/clair.png` devient la source unique de l'icône
  (`MauiIcon`), à la place de `Resources/AppIcon/appicon.svg` + `icon.png` de premier
  plan. Plus aucune couleur de fond ni échelle de premier plan à maintenir : l'icône
  publiée est le fichier tel quel.
- **Logo dans la barre de titre** : à gauche du titre, le logo GalliDelay Cam (32×32),
  en variante claire ou sombre selon le thème
  (`{AppThemeBinding Light=clair_interface.png, Dark=sombre_interface.png}`). Le nom de
  l'application et son numéro de version restent affichés à côté.
  **Retiré en 0.10.11** : le logo ne sert finalement que d'icône d'application.

### Modifié
- `Views/CameraPage.xaml` : `Shell.TitleView` passe d'une pile verticale (titre +
  version) à une pile horizontale logo + titre + version.
- `Delay Cam.csproj` : les deux variantes sont déclarées en `MauiImage`
  (`ico/clair.png` → `clair_interface.png`, `ico/sombre.png` → `sombre_interface.png`).
- `docs/PUBLICATION_GOOGLE_PLAY.md` : la fiche Play cite la nouvelle source de l'icône.

---

## [0.10.9-beta.1] - 2026-12-20

Une cadence **prouvée** (vidéo réellement enregistrée) ne peut plus être déclarée « non
prise en charge ». `versionCode` **1009**.

### Corrigé — « 240 fps non pris en charge » après une vidéo réussie en 240 fps (Pura)
- **Cause** : la mémoire des capacités ne retenait que les *échecs*. Après un premier
  essai réussi et un enregistrement, deux échecs ultérieurs (HAL momentanément occupé
  après l'arrêt de l'encodeur) suffisaient à retirer la cadence du sélecteur — alors que
  la vidéo prouvait le contraire.
- **Correctifs** :
  - **une cadence confirmée n'est plus jamais retirée** : la confirmation vient de
    l'aperçu (images + non noir) **et désormais aussi d'un enregistrement réellement
    écrit** (`Ralenti haute cadence écrit : …` → capacité confirmée). Un échec ultérieur
    ne fait que replier la session en cours ;
  - une **lecture de capacités ratée** (`StreamConfigurationMap` indisponible, exception)
    ne dégrade plus le maximum annoncé : plus de faux « non pris en charge » ;
  - l'interface distingue enfin les deux cas : « *240 fps désactivés temporairement
    (échecs à répétition) — Diagnostic pour réessayer* » vs « *240 fps non pris en
    charge : cette caméra plafonne à X fps* ».
- **Confort** : l'arrêt d'un enregistrement haute cadence se fait **hors du thread UI**
  (l'attente de fin de drain pouvait figer l'écran jusqu'à 6 s).
- **Diagnostic** : la ligne `Mode capture HAUTE CADENCE` indique maintenant la caméra et
  l'état de la capacité (`disponible` / `retirée`).

---

## [0.10.8-beta.1] - 2026-12-20

Détection haute cadence **auto-correctrice** : un incident isolé ne retire plus une
cadence, et un échec n'est plus imputé à la mauvaise caméra. `versionCode` **1008**.

### Corrigé — comportement erratique de la détection haute cadence (0.10.7)
- **La dorsale « perdait » le 240 fps** : le moindre incident (bascule de caméra, HAL
  occupé, scène sombre) inscrivait un verdict définitif et bridait le sélecteur.
  Désormais :
  - un échec **isolé** ne retire pas la cadence du sélecteur — elle reste sélectionnable
    pour réessayer ; il faut **2 échecs consécutifs sans succès** pour la retirer ;
  - tout **succès** (images reçues + aperçu non noir) remet le compteur à zéro ;
  - le retrait est **temporaire (24 h)** : ensuite la cadence est réessayée
    automatiquement ;
  - un **aperçu noir** ne compte plus comme défaut de capacité (une scène très sombre
    donnait un faux positif) : seules l'absence totale d'images et un refus de session
    comptent ;
  - *Diagnostic → Réinitialiser les cadences testées* lève immédiatement tout blocage.
- **La frontale « réessayait » le 240 fps** : les verdicts étaient enregistrés sous
  `_cameraId`, qui change dès qu'une bascule est demandée — un échec tardif de la
  frontale était donc imputé à la dorsale (et inversement). L'essai mémorise maintenant
  la caméra qui l'a **réellement exécuté** (`_highSpeedCameraId`).
- **Cadence affichée cohérente** : après un repli, l'UI affiche la cadence réellement
  captée (30 fps) tout en gardant les cadences hautes sélectionnables (non grisées tant
  qu'elles ne sont pas bloquées).
- **Nettoyage** : les clés de verdict de la 0.10.7 sont ignorées et effacées par la
  réinitialisation (aucun blocage hérité).

---

## [0.10.7-beta.1] - 2026-12-20

Détection haute cadence **vérifiée** : une cadence que le HAL déclare mais ne tient pas
n'est plus proposée. `versionCode` **1007**.

### Corrigé — 240 fps proposé alors que l'aperçu est cassé (Pura, caméra frontale)
- **Symptôme** : en frontale sur le Pura, le sélecteur propose jusqu'à **240 fps** ;
  choisir cette cadence donne une image dégradée (même limitation que celle documentée
  pour le HONOR).
- **Cause** : `getHighSpeedVideoFpsRanges()` **déclare** 240 fps, mais la session
  contrainte ne produit qu'un aperçu noir (ou aucune image). La détection ne s'appuyait
  que sur cette déclaration, et après l'échec la cadence restait annoncée.
- **Correctif — capacités vérifiées à l'exécution, puis mémorisées par caméra** :
  - une session contrainte n'est déclarée utilisable qu'après **images reçues + aperçu
    non noir** (`Aperçu haute cadence confirmé`, verdict `ok`) ;
  - **session contrainte refusée**, aperçu noir (2 mesures sur 5 zones) ou aucune image
    → la combinaison (caméra, cadence) est **mémorisée comme inutilisable** (`ko`) : le
    sélecteur ne la propose plus, le moteur repart en session normale et l'UI est
    resynchronisée ;
  - un repli **thermique** ne condamne pas la cadence (ce n'est pas un défaut de
    capacité) ;
  - `Cadence maximale tenable` distingue désormais la haute cadence **vérifiée** et
    indique combien de cadences ont été refusées sur l'appareil.
- **Filtre matériel** : plus aucune haute cadence proposée sur les caméras de niveau
  `LEGACY` / `EXTERNAL` (les sessions contraintes n'y sont pas fiables).
- **Mesure d'aperçu noir fiabilisée** : deux échantillons espacés de 2 s — une scène très
  sombre ne condamne plus la cadence sur une seule mesure.
- **Diagnostic** : nouvelle entrée *Réinitialiser les cadences testées* (ligne de statut
  → Diagnostic) pour oublier les verdicts (mise à jour du firmware, faux positif).

---

## [0.10.6-beta.1] - 2026-12-20

Version livrée : elle regroupe les correctifs des builds de test **0.10.2 à 0.10.5**
(jamais publiés, conservés ci-dessous comme trace du diagnostic) — aperçu figé,
veille/verrouillage, thermique, journaux allégés, version dans la barre. Aucun
changement de comportement supplémentaire. `versionCode` **1006**.

Récapitulatif :

| Correctif | Détail |
|---|---|
| **Aperçu figé** (0.10.3) | `DelayFrameRing` : index logique utilisé comme case physique → horodatage figé dès que le buffer était plein (≈15 s). Corrigé + testé hors application. |
| **Veille / verrouillage** (0.10.2, 0.10.5) | écran maintenu allumé (et réaffirmé au retour), caméra suspendue derrière le verrouillage et rouverte au déverrouillage, ouverture différée au lieu d'échouer (`CAMERA_DISABLED`). |
| **Thermique / réouverture** (0.10.2) | niveau thermique suivi, repli hors session contrainte dès « modéré », réouverture sans abandon (toutes les 10 s), repli après 3 échecs. |
| **Gel du rendu** (0.10.2) | témoin de frame affichée : réinitialisation ciblée puis redémarrage du pipeline ; journal explicite. |
| **Journaux** (0.10.4) | politique Debug/Info explicite ; en Release seuls les jalons utiles et les erreurs sont écrits, rien ne quitte l'appareil. |
| **Interface** (0.10.5) | numéro de version dans la barre de titre, 12 dp sous le titre, hors de la fenêtre caméra. |

---

## [0.10.5-beta.1] - 2026-12-19

Version rapprochée du titre (dans la barre) et ouverture caméra différée derrière
l'écran de verrouillage. `versionCode` **1005**.

### Modifié — version dans la barre de titre, rapprochée du titre
- Titre et version sont désormais empilés dans un `Shell.TitleView` : **12 dp d'écart**
  (moitié des 24 dp mesurés auparavant) et la version ne longe plus le bord de
  l'aperçu. La hauteur de la barre est portée à **74 dp**
  (`CenteredTitleToolbarTracker`) : le bloc est centré, ce qui laisse ~11 dp au-dessus
  de la fenêtre caméra (contre 2,6 dp avant).
- Aucun élément de la fenêtre caméra n'est modifié (plus de bandeau superposé).

### Corrigé — ouverture caméra derrière l'écran de verrouillage
- Android refuse la caméra tant que l'activité n'est pas réellement visible
  (`CAMERA_DISABLED`, « cannot open camera from background »). Au lieu d'essayer,
  d'échouer et d'écrire une pile d'exception, le moteur **diffère** l'ouverture
  (`Ouverture différée (…) : … ouverture au déverrouillage`) et la déclenche au
  déverrouillage : plus aucun cycle de réouverture derrière l'écran de verrouillage.

---

## [0.10.4-beta.1] - 2026-12-19

Journaux allégés en production. `versionCode` **1004**.

### Modifié — journaux : seul l'utile est écrit en Release
- Politique explicite : `Trace`/`Debug` = diagnostic fin (jamais écrit en Release, et
  non formaté quand c'est coûteux), `Info` = jalons utiles, `Warn`/`Error` = anomalies.
  Le niveau appliqué est désormais écrit en tête de session.
- Passés en `Debug` (invisibles en production) : dump **clé par clé** de la requête de
  capture (~90 lignes par ouverture), trace de rendu toutes les 2 s, débit d'encodage
  par seconde, « +N images » de l'encodeur haute cadence, cible de session
  (`ImageReader` / `SurfaceTexture`), inventaire des caméras à chaque ouverture,
  « Périphérique inchangé », « Surface dimensionnée ».
- Restent en `Info` : environnement, ouverture caméra (id, face, mode, taille),
  session configurée, première frame exploitable, pulsation toutes les 10 s (état
  capteur **et** état système), actions utilisateur, cycle de vie, enregistrement et
  fichier écrit, changements d'état système, erreurs et récupérations.
- Rappel : aucun journal ne quitte l'appareil (écriture locale, 15 sessions
  conservées, partage manuel depuis le menu Diagnostic).

---

## [0.10.3-beta.1] - 2026-12-19

Correctif de fond de l'aperçu figé + numéro de version affiché. `versionCode` **1003**.

### Corrigé (critique) — aperçu figé dès que le buffer de délai était plein
- **Cause** : `DelayFrameRing.FindClosestSlot` renvoie un **index logique** (0 = la
  plus ancienne frame), mais `GetFrameTimestampAt` et `TryCopyFrameAt` l'utilisaient
  comme **case physique** du tableau. Tant que le buffer se remplit, les deux
  coïncident ; une fois plein (≈15 s), la case lue ne change plus : le rendu recevait
  toujours le même horodatage et n'envoyait plus de texture au GPU → **image figée**
  jusqu'au redémarrage du pipeline (d'où le cycle « gel → réinitialisation » toutes
  les ~40 s observé sur le HONOR). En mode différé, la frame affichée était aussi la
  mauvaise (mauvais horodatage **et** mauvaises données).
- **Correctif** : conversion `LogicalToSlot(…)` aux deux endroits, et renommage en
  `FindClosestLogicalIndex` (le nom dit désormais ce que la méthode renvoie).
- **Vérifié hors application** : test autonome du buffer (remplissage + 40 rotations) ;
  l'ancien code renvoie un horodatage figé et une frame incohérente, le nouveau suit
  chaque publication.
- Le garde-fou « Aperçu figé » de la 0.10.2 reste en filet de sécurité : il ne doit
  plus se déclencher en marche normale.

### Ajouté — numéro de version sous le titre
- La version s'affiche en petit sous le titre de la barre (`v0.10.3-beta.1`), lue
  depuis `AppInfo` (source unique : `Directory.Build.props`), sans risque de
  désynchronisation avec le CHANGELOG.

---

## [0.10.2-beta.1] - 2026-12-19

Diagnostic et robustesse : détection du gel d'aperçu, veille, thermique.
`versionCode` **1002**.

### Autres correctifs de stabilité — veille, thermique, réouverture
- **Maintien de l'écran allumé réaffirmé** : `MainActivity.OnResume` repose
  `FLAG_KEEP_SCREEN_ON` (certaines surcouches constructeur — MagicOS, One UI —
  réappliquent leurs propres attributs de fenêtre), et `CameraPage` maintient l'écran
  allumé pendant l'aperçu via `DeviceDisplay.KeepScreenOn`, relâché à la sortie de la
  page. La mise en veille faisait passer l'activité en arrière-plan : Android révoque
  alors la caméra, et l'aperçu pouvait rester figé sur la dernière image au retour.
- **Réouverture sans abandon** : après les 5 tentatives rapprochées, le moteur continue
  à rouvrir la caméra toutes les 10 s. Auparavant il abandonnait (« Caméra indisponible
  — relancez l'application »), ce qui laissait l'image figée pour de bon.
- **Repli hors haute cadence après 3 échecs** : la session contrainte
  (60/120/240 fps) est abandonnée au profit du mode normal, plus robuste, au lieu de
  réessayer indéfiniment la même configuration.
- **Étranglement thermique surveillé** : niveau `PowerManager.getCurrentThermalStatus`
  (API 29+) mesuré à chaque battement ; dès le niveau `modéré`, la session contrainte
  est abandonnée sans interrompre un enregistrement. Une session 240 fps qui chauffe
  cessait de livrer des images : c'est la cause typique du gel « au bout d'un moment ».
- **Veille et thermique journalisés** : écran, verrouillage, économie d'énergie et
  niveau thermique apparaissent à chaque changement, dans la pulsation (`camera.log`)
  et dans chaque `Récupération demandée (…)`. Une alerte explicite est écrite si
  l'écran s'éteint alors que la capture est censée tourner.
- **Diagnostic sur le téléphone** : appui sur la ligne de statut → *État système
  (veille, thermique)* affiche l'état réel (écran, verrouillage, économie d'énergie,
  niveau thermique) au moment du constat.
- **Verrouillage de l'écran pris en charge** : Android refuse l'accès caméra derrière
  le verrouillage (`CameraDisabled`). Le moteur suspend désormais la caméra dès que
  l'écran est verrouillé et la rouvre au déverrouillage — aucun `OnResume` n'est émis
  à ce moment-là — au lieu de réessayer en boucle.
- **Gel du rendu détecté** : le rendu signale chaque frame **réellement affichée**. Si
  la capture continue de livrer des frames mais que l'image ne change plus pendant
  3 s, le moteur réinitialise l'état d'affichage (`Aperçu figé : réinitialisation du
  rendu`), puis recrée le pipeline en cas de récidive. Journal :
  `Aucune nouvelle image affichée depuis … : gel du rendu, pas de la capture`.

---

## [0.10.1-beta.1] - 2026-12-19

Correctifs de la haute cadence (choix de cadence, zoom, aperçu), journalisation
cloisonnée et artefacts renommés. `versionCode` **1001**.

### Corrigé (critique) — 60/120/240 fps : aperçu violet + « Aucune image reçue » (Pura, frontale)
- Symptôme : caméra **frontale** en 240 fps sur le Pura, l'aperçu se coupe (moitié
  violette) et affiche « Aucune image reçue de la caméra » ; seul le 30 fps marchait.
- Cause : le moteur concluait « 240 fps tenable » à partir des seules **déclarations**
  du capteur (`getHighSpeedVideoFpsRanges`). Quand la session contrainte était refusée,
  il retombait en session **normale en gardant 240 fps comme cadence demandée**, puis
  imposait la plage AE la plus élevée annoncée (ex. `[60,60]`) à une taille de flux qui
  ne la tient pas. Le HAL accepte la session et ne livre **aucune frame** : session
  « configurée », aucune erreur, puis 5 réouvertures et « caméra indisponible ».
- Correctifs (`CameraEngine`) :
  - `ReadMaxFrameRateForCaptureSize()` : plafond réel de cadence, lu par
    `getOutputMinFrameDuration(YUV_420_888, taille retenue)`.
  - `UpdateMaxSupportedFps()` ne compte plus la haute cadence comme tenable après un
    refus du HAL → `MaxSupportedFps` retombe à 30/60 et le sélecteur grise 60/120/240.
  - Le repli « plage AE la plus élevée » ne dépasse plus le plafond réel.
  - Nouveau repli unique **sans plage AE** quand le flux reste muet : le HAL choisit sa
    cadence, au lieu de relancer à l'identique jusqu'à l'abandon.
  - Message explicite côté UI : « 240 fps indisponibles : capture à 30 fps ».
- Conséquence : le 60 fps passe désormais par une session **normale** (plage AE
  `[60,60]`) quand elle existe, sans dépendre du chemin contraint, plus fragile.

### Corrigé — fausse alerte « aperçu noir » et zoom démesuré en ralenti
- **Fausse alerte** : le détecteur ne lisait **qu'un patch 8×8 dans un coin** avec un seuil
  de 40/255. Une zone sombre de l'image suffisait donc à afficher « Haute cadence :
  aperçu noir (limitation du HAL) » alors que l'aperçu était parfait. Désormais :
  **5 zones de 16×16** (4 coins + centre), au moins 30 images reçues et 5 s d'attente,
  seuil 8/255 (noir complet uniquement). Le journal donne la mesure :
  `Aperçu haute cadence confirmé (276 images, max 13/255 sur 5 zones)`.
- **Diagnostic corrigé** : en session contrainte le HONOR mesure 13-16/255 contre
  128-130/255 en 30 fps sur la même scène. L'image n'est donc pas « remplie de noir » par
  le HAL, elle est **très sombre** : le mode haute cadence perd en sensibilité et
  l'exposition est bornée par la durée de frame (1/60 à 1/120 s). C'est physique.
- **Zoom plafonné à 2,0× en ralenti** (`ApplyZoomLimitForMode`) : en session contrainte le
  HAL ne change pas d'objectif, donc au-delà de 2× il n'y a plus que du recadrage
  numérique du grand-angle — l'image devient floue alors qu'en 30 fps le téléphone bascule
  sur son téléobjectif. Le ruban gradué et la pilule adoptent la plage du mode
  (1×-2× en ralenti, plage complète du capteur en 30 fps) et le moteur est resynchronisé
  (`CameraView.SetZoom` dans `ApplyZoomRange`).

### Modifié — ruban de zoom sans fond
- Le bandeau sombre semi-transparent derrière les graduations est supprimé : traits,
  libellés et repère bordeaux se dessinent directement sur l'image. La **zone tactile est
  inchangée** (celle du `GraphicsView`, indépendante du dessin) — vérifié sur appareil :
  glissement sur le ruban → `Zoom au défilement : 2,7×`, et la luminance de la bande passe
  de 62/255 (assombrie par le fond) à 90/255 (identique à l'image voisine).

### Artefacts renommés
- Les livrables s'appellent désormais `GDCam-<version>-vc<code>.aab`,
  `GDCam-<version>-vc<code>-native-symbols.zip` et `GDCam-<version>-vc<code>.apk`
  (au lieu de `GalliDelayCam-…`).

### Corrigé — haute cadence : zoom inopérant, statut bloqué, aperçu noir (HONOR VKJ-NX9)
- **Zoom en session contrainte** : `SetZoom` refusait tout changement en haute cadence
  (« Zoom ignoré en mode haute cadence »). Le moteur conserve désormais la requête de la
  rafale (`_highSpeedRequestBuilder`) et la réémet via `createHighSpeedRequestList` +
  `setRepeatingBurst` sur le thread caméra (`UpdateHighSpeedZoom`). Vérifié sur appareil :
  `Zoom au défilement : 2,9×` sans erreur en 60 fps.
- **Statut bloqué sur « Caméra arrière en cours d'ouverture »** : en session contrainte il
  n'y a pas d'`ImageReader`, donc `PreviewReady` n'était jamais émis. Il l'est maintenant
  dès que l'encodeur haute cadence draine ses premières images (« Aperçu haute cadence
  actif (60 fps, zoom disponible) »).
- **Aperçu noir en 60/120/240 fps** : diagnostiqué par mesure (compteur d'images de la
  SurfaceTexture + échantillon du framebuffer). Le HAL livre ~200 images/s à la
  SurfaceTexture mais leur contenu est noir (échantillon max 11/255 alors que la même
  scène en 30 fps mesure 130/255). L'application le **dit** désormais au lieu de laisser
  un écran noir muet : « Haute cadence : aperçu noir (limitation du HAL) — repasser en
  30 fps », et le journal explique le diagnostic. C'est une limitation du HAL
  constructeur (MagicOS), non contournable via Camera2.
- **Retour en 30 fps après une session contrainte** : le rendu est réinitialisé (compteurs,
  géométrie, frame courante) pour repartir proprement. Sur le HONOR de test, l'image peut
  rester noire jusqu'à un changement de caméra : c'est un état du HAL après une session
  contrainte (reproduit hors application), pas un blocage de l'application.
- **Recap des échecs silencieux** : `OnCaptureFailed`, `OnCaptureBufferLost` et
  `OnCaptureSequenceAborted` sont maintenant tracés (voir la section journaux).

### Ajouté — journaux cloisonnés par domaine + journal `camera.log` détaillé
- Chaque lancement crée désormais **un dossier de session**
  (`Logs/delaycam_AAAAMMJJ_HHMMSS/`, 15 conservés) contenant **un fichier par
  domaine** : `application.log` (tout, chronologie), `camera.log`, `preview.log`,
  `enregistrement.log`, `stockage.log`, `interface.log`. Un fichier n'apparaît
  qu'à sa première ligne.
- Routage **sans toucher l'existant** : `LogDomains.FromCategory` mappe les
  catégories historiques (`AppLog.Info("Camera", …)` → `camera.log`), et le nouveau
  `LogHub.Camera` / `.Preview` / `.Recording` / `.Storage` / `.Ui` permet un choix
  explicite. Toujours un seul thread d'écriture (aucun I/O sur les threads caméra
  et GL), et `application.log` conserve la chronologie complète pour corréler.
- `CameraDiagnostics` (nouveau) alimente `camera.log` avec : **inventaire** des
  caméras (face, niveau matériel, capteurs physiques), **identité de l'objectif**
  à chaque ouverture (orientation, taille active, focales, ouvertures, plage de
  zoom, focales de chaque capteur physique), **dump complet des clés de la requête
  de capture**, puis un suivi continu du capteur.
- **Suivi détaillé** : pulsation toutes les ~10 s au niveau Info (cadence, buffer,
  état AE/AF/AWB, ISO, temps d'exposition, état mécanique de l'objectif, capteur
  physique actif) — donc présente en production, et `Objectif physique actif : N`
  à chaque bascule décidée par le HAL pendant un zoom.
- **Erreurs du HAL enfin visibles** via `CaptureCallback` (qui n'était pas branché,
  `null` était passé à `SetRepeatingRequest`) : `OnCaptureFailed` (requête rejetée
  + raison/séquence/image), `OnCaptureBufferLost` (image perdue), `OnCaptureSequenceAborted`,
  code d'erreur du périphérique accompagné de sa cause probable, et exception du
  thread caméra avec pile complète.
- Menu Diagnostic : nouvelle entrée **Partager le journal caméra** (le plus utile
  à transmettre) ; *Partager le journal complet* envoie `application.log`, et
  *Infos version* affiche le dossier de session et la liste des fichiers.
- `docs/DEVELOPPEMENT.md` : section des journaux réécrite (structure du dossier,
  rôle de chaque fichier, contenu de `camera.log`, ordre de lecture d'un écran noir).

## [0.10.0-beta.1] - 2026-12-18

Nouvelle fonctionnalité (zoom) + correction de comportement de la bascule caméra :
`versionCode` **1000**.

### Corrigé (critique) — haute cadence refusée : aperçu violet + « Surface size … »
- Symptôme : sur une caméra dont la liste haute cadence ne contient que `1920x1080`,
  choisir 60/120/240 fps affichait un aperçu violet coupé et l'erreur
  `Erreur création session : Surface size 1280x720 is not part of the high speed supported
  size list [1920x1080]`.
- Cause : la **SurfaceTexture d'aperçu** de la session contrainte était configurée en dur
  à `1280x720` (`PreviewRenderer`), alors que le HAL n'acceptait que la taille annoncée par
  `getHighSpeedVideoSizes` (ici 1920x1080). La session était donc refusée et la texture,
  jamais alimentée, laissait l'image déchirée en violet.
- Correctif : la SurfaceTexture est désormais configurée à la **taille retenue par le
  moteur** (`GetHighSpeedSurface(width, height)` → `SetHighSpeedBufferSize`), donc à une
  taille garantie par le HAL.
- Filet de sécurité : si la session contrainte est malgré tout refusée,
  `FallbackFromHighSpeed()` abandonne la haute cadence, **repasse en mode normal** et
  l'annonce (`… fps indisponible sur cette caméra : mode normal rétabli`) au lieu de
  laisser un aperçu cassé et un message permanent.

### Corrigé — la bascule caméra passait par les objectifs arrière
- `ToggleCamera()` parcourait la liste des ID de caméra : sur un téléphone à trois
  objectifs arrière (Huawei Pura 80 testé), un appui passait d'un objectif à l'autre
  avant d'atteindre la frontale. La bascule raisonne désormais par **face**
  (`LensFacing`) : arrière ↔ frontale, et côté arrière la **caméra logique** (celle qui
  regroupe les capteurs) est privilégiée — c'est elle qui sait changer d'objectif.

### Ajouté — zoom **au pincement** avec changement d'objectif automatique
- Le zoom se pilote **uniquement par pincement** sur l'aperçu (`PinchGestureRecognizer`
  sur une couche tactile dédiée, sous les overlays d'information). **Aucune barre de zoom**
  dans le panneau du bas : la ligne « Zoom » a été retirée, le panneau retrouve ses trois
  lignes (Délai, boutons, Picker caché).
- Nouveau `Controls/ZoomRulerView` : un **ruban gradué** dessiné en `GraphicsView` qui
  **défile** en bas de la fenêtre caméra (graduations majeures annotées `1×`, `2×`…), avec
  le **facteur courant dans une pilule à filet blanc** de la même épaisseur que le ruban.
  Le **repère central est court et bordeaux** (`#8B1E2B`) : un trait sur toute la hauteur
  masquait les chiffres qui défilent derrière. Il n'apparaît que si le capteur expose du
  zoom, et se réinitialise à 1× après une bascule.
- Le facteur est appliqué par **`CONTROL_ZOOM_RATIO`** (API 30+) — repli
  `SCALER_CROP_REGION` sinon — **sans recréer le pipeline** : seule la requête répétée
  est réémise (`SetZoom` → `StartRepeating`). Les envois sont limités (écart ≥ 1 % ou
  100 ms) pour ne pas saturer la file de requêtes caméra pendant le geste.
- Sur une caméra logique (plusieurs objectifs), c'est le service caméra qui choisit
  l'ultra grand-angle / grand-angle / téléobjectif selon le facteur, comme l'application
  photo native. Relevé sur le HONOR de test : plage **1,0–8,0× en mode `zoomRatio`**.
- `ReadZoomCapabilities` relit la plage à chaque changement de caméra ; le ruban repart
  de 1× après une bascule (chaque capteur ayant sa propre plage).
- Zoom ignoré en mode haute cadence (session contrainte) — journalisé.

### Ajouté — ruban pilotable au doigt + retour clic/haptique
- **Glisser sur le ruban** change le zoom (`PanGestureRecognizer` sur `ZoomRulerView`,
  vers la gauche = zoomer) : un glissement sur toute la largeur parcourt ~65 % de la
  plage, ce qui complète le pincement sur les appareils où le geste à deux doigts est
  capté par la surface OpenGL. Le résultat du geste est journalisé
  (`Zoom au défilement : N×`).
- **Petit clic + vibration légère à chaque cran de 0,25× franchi** (et non à chaque
  événement de geste, qui ferait vibrer en continu) : `HapticFeedback.Click` +
  `AudioManager.PlaySoundEffect` (clic système, donc respectueux du réglage « son des
  touches »). Un seul point d'application du zoom (`ApplyZoomValue`) sert le pincement
  et le ruban, ce qui garantit un comportement identique.

### Ajouté — résolution de capture négociée avec le HAL
- Plus aucune taille en dur : `ChooseCaptureSize()` lit `getOutputSizes(YUV_420_888)` et
  retient la **plus petite taille ≥ 720p** (dimensions paires, surface ≤ 1080p). Un
  `1280×720` imposé faisait échouer la création de l'`ImageReader` sur les modèles qui
  n'exposent pas cette taille.
- Replis successifs : plus grande taille exposée, puis 1280×720 ; tout est journalisé
  (`Taille de capture retenue : … (N tailles YUV disponibles)`). Vérifié sur le HONOR :
  `1280x720 (33 tailles YUV disponibles)`.
- `docs/DEVELOPPEMENT.md` : nouvelle section **Adaptativité** — tableau de tout ce qui est
  négocié (résolution, haute cadence, encodeur, AE, zoom, caméra, orientation, stockage,
  insets, largeur d'écran), ce qui reste volontairement fixe, et les lignes de journal à
  lire sur un nouvel appareil.

### Modifié — interface qui ne déborde plus sur les petits écrans
- La barre des quatre boutons passe de `WidthRequest="380"` à `HorizontalOptions="Fill"`
  (+ `SpaceEvenly`) : plus de débordement sur un écran de 320 dp.
- Les deux cartes (fin d'enregistrement, menu FPS) utilisent `MaximumWidthRequest`
  (300 / 280 dp) + marge 24 dp au lieu d'une largeur fixe : elles se réduisent sur les
  écrans étroits.

## [0.9.1-beta.1] - 2026-12-18

Correctif post-release : `versionCode` **901** — le **900** est déjà importé dans Play, son
code est donc réservé (un `versionCode` ne sert jamais deux fois).

### Corrigé — « Caméra arrière en cours d'ouverture » restait affiché
- Le message est émis par le moteur à chaque (ré)ouverture de caméra, mais l'UI ne
  l'effaçait que sur `PreviewReady`. Quand il arrivait **après** le premier rendu
  (bascule de caméra, changement de cadence, retour au premier plan), il se posait après
  l'effacement et restait collé au bas de l'aperçu **indéfiniment**, alors que l'image
  était déjà affichée.
- Il est désormais traité comme un état **transitoire** :
  `UpdateStatus(status, autoClear: true)` (effacement automatique après 3 s, comme les
  autres notices). Vérifié sur appareil : les séries de bascules 120/240 fps ne laissent
  plus de message résiduel.

## [0.9.0-beta.1] - 2026-12-18

**Release de production** (canal Play : production) : `versionCode` **900**.

> Passage `0.8.x` → `0.9.0` : changement de comportement (verrouillage portrait, refonte de
> l'écran caméra, nouveau nommage des vidéos, correctif d'enregistrement), donc MINOR selon
> la table ci-dessus ; le `versionCode` dérivé passe de 803 à **900**. Les builds
> intermédiaires de la journée (801, 802, 803) restent tracés ci-dessous : un `versionCode`
> ne doit jamais servir deux fois.

### Production — artefact livré
- `Delay Cam.csproj` fige les réglages Release : `AndroidPackageFormat=aab`,
  `RunAOTCompilation=true` (aucun JIT pendant la capture), `AndroidLinkMode=SdkOnly`,
  `AndroidCreatePackagePerAbi=false` — un build lancé à la main produit donc le même
  artefact que `scripts\Build-AndroidBundle.ps1`.
- Journalisation bridée en production : `AppLog.MinimumLevel = Info` en Release, et
  `AppLog.IsDebugEnabled` évite le **formatage** des lignes de diagnostic dans les boucles
  chaudes (heartbeat, statistiques d'encodage par seconde, mesure de cadence).
- `versionName` **0.9.0-beta.1**, `versionCode` **900**, `minSdk 24`, `targetSdk 36`,
  signé avec la clé d'upload (`Signing.props`), package `com.tlbstudio.gallidelaycam`.

### Corrigé (critique) — écriture des vidéos refusée (`EACCES`) en stockage scopé
- Symptôme : « Impossible de démarrer l'encodage : … `open failed: EACCES (Permission
  denied)` » au premier enregistrement après une réinstallation de l'application.
- Cause : l'encodeur écrivait le MP4 **en chemin direct** dans
  `/storage/emulated/0/DCIM/Camera`. En stockage scopé (Android 10+), un fichier homonyme
  laissé par une installation précédente est **invisible** pour l'application (le compteur
  repartait donc à `01`) mais reste protégé en écriture → `EACCES`.
- Correctif : nouveau `Platforms/Android/Camera/MediaStoreVideoFile.cs`. L'entrée est
  créée dans **MediaStore** (`relative_path = DCIM/Camera`, `is_pending = 1`), le
  `MediaMuxer` écrit dans le **descripteur de fichier** fourni par le `ContentResolver`,
  puis le média est publié (`is_pending = 0` : visible dans la galerie, sans scan). Appliqué
  à l'encodeur normal **et** à l'encodeur haute cadence.
- Le rang du jour (`DelayCam - NN - …`) est désormais calculé par une requête **MediaStore**
  (`_display_name LIKE 'DelayCam - %'`) au lieu d'un listage du dossier DCIM.
- Aucune permission supplémentaire : `WRITE_EXTERNAL_STORAGE` reste limitée à
  `maxSdkVersion=28` (Android 7-9 uniquement), et Android 10+ passe par MediaStore.

### Ajouté — politique de confidentialité en ligne
- `docs/privacy.html` : page HTML autonome (mise en page incluse, lisible sur mobile),
  source unique du texte publié et de l'URL déclarée dans Google Play. Contenu :
  éditeur, absence de collecte, données locales, autorisations, partage, conservation,
  enfants, sécurité, contact (`adrienga@outlook.com`).
- Publiée par GitHub Pages : <https://adrienga-prog.github.io/delay-cam/>
  (site de projet servi depuis la branche `gh-pages` : `index.html` + `.nojekyll`,
  HTTPS forcé, aucun domaine personnalisé).
- `docs/POLITIQUE_CONFIDENTIALITE.md` devient un simple renvoi vers cette page
  (plus de contenu dupliqué).
- `docs/PUBLICATION_GOOGLE_PLAY.md` §7 : trois façons d'obtenir une URL publique ;
  le dépôt `adrienga-prog/delay-cam` est désormais **public**, donc GitHub Pages y est
  gratuit (un dépôt privé exigerait un plan payant).

### Modifié — bouton d'interversion caméra dans la barre d'actions
- Le bouton de bascule avant/arrière quitte la surimpression en haut à droite et
  rejoint les trois boutons d'action du bas (Démarrer, Enregistrer, FPS), avec
  l'icône `interv.png` et le libellé « Caméra ».
- `Resources/Images/Interv.png` renommé `interv.png` : MAUI n'accepte que des noms
  de ressources en minuscules.
- Aucun changement de comportement : même gestionnaire `OnSwitchCameraClicked`,
  même appel `CameraView.SwitchCamera()`.

### Modifié — application verrouillée en **portrait**
- `Platforms/Android/MainActivity.cs` : `ScreenOrientation = ScreenOrientation.Portrait`
  sur l'activité principale → `android:screenOrientation="portrait"` dans le manifeste
  généré. L'interface est dessinée pour une fenêtre haute, et tourner l'appareil
  recréait la surface d'aperçu et recalculait la rotation d'aperçu au milieu d'un
  enregistrement, sans aucun bénéfice.
- iOS et Mac Catalyst alignés : `UISupportedInterfaceOrientations` (et la variante
  `~ipad`) ne contient plus que `UIInterfaceOrientationPortrait`.
- Limite connue : depuis Android 16 (API 36, cible du projet), le système ignore ce
  verrou sur les **grands écrans** (smallest width ≥ 600 dp : tablettes, dépliés). Les
  téléphones restent verrouillés.

### Modifié — surimpressions de l'aperçu
- `StatusLabel` (« Aperçu en direct », « Enregistrement (30 fps) »…) ne flotte plus au
  milieu de l'image : les textes d'état sont empilés dans un bandeau unique
  `PreviewInfoPanel` ancré en bas (`VerticalOptions="End"`, marge 12/8), au plus près du
  panneau de contrôle. Il contient, de haut en bas : remplissage du buffer, avertissement
  de cadence, puis la ligne de statut (l'appui ouvre toujours le diagnostic).
- La **durée d'enregistrement et le chronomètre restent en HAUT** de l'aperçu
  (gauche / droite, marge 12) : ce sont des indicateurs permanents pendant la capture,
  ils ne doivent pas se mêler à la ligne de statut.
- Pastilles de chrono **100 % arrondies** : hauteur fixe 34 dp et
  `RoundRectangle CornerRadius="17"` (moitié de la hauteur) au lieu de 8 dp, qui
  laissait des coins visibles. Marges internes portées sur le `Border` (`14,0`).
- Bloc **Délai collé sous l'aperçu** : **18 dp** au-dessus (aperçu → bloc Délai, moitié
  des 36 dp intermédiaires) et **40 dp** en dessous (bloc Délai → boutons). Obtenu par
  `ControlPanel Padding="15,18,15,40"`, `RowSpacing="0"` et une marge basse de 40 dp sur
  la ligne Délai (le `RowSpacing` à 0 évite que l'écart s'ajoute aussi sous les
  boutons) ; `ApplyNavigationBarPadding()` aligné.
- Boutons d'action (et leurs libellés) **écartés de la barre de navigation** : marge
  basse du panneau portée à **40 dp** (20 dp à l'origine), la barre système s'ajoutant
  encore via `navBarDp`.

### Corrigé (critique) — « Impossible de sauvegarder la vidéo » par intermittence
- Cause racine : `YuvFrameCopy.ReadPlane` (copie d'encodage) et `SamplePlane` (copie
  d'aperçu) mesuraient `buffer.Remaining()` **avant** de repositionner le
  `ByteBuffer` du plan à 0. Or la copie d'aperçu lit les mêmes plans juste avant : la
  position reste en fin de buffer, `Remaining()` vaut 0, la copie d'encodage échoue
  **pour chaque frame**, l'encodeur encode **0 image**, `StopAsync` supprime le fichier
  vide et l'UI affiche « Échec de l'enregistrement ».
- Preuve sur appareil (journal 21:24 / 21:26) : `capture=60 stockées=60` (caméra à
  30 fps), encodeur `encodage : 0 frames`, `pool=6`, `file=0`, `drops=60` par 2 s →
  frames jetées à la copie, pas à l'encodage.
- Correctif : `buffer.Position(0)` **avant** `Remaining()` dans les deux méthodes
  (relire le plan entier est le comportement attendu de toute façon).
- Diagnostic ajouté : une copie d'encodage ratée est désormais journalisée en `ERROR`
  avec `YuvFrameCopy.Describe(image)` (5 premières occurrences), au lieu d'être
  silencieuse.
- `EncoderSupports` : `GetCapabilitiesForType("video/avc")` était appelé sur **tous**
  les encodeurs (y compris audio AAC), ce qui levait « codec does not support type »,
  interrompait la boucle et faisait conclure à tort « aucune taille d'encodage ne tient
  30 fps ». Filtre sur `GetSupportedTypes()` + `try/catch` par codec.
- Bloc **Délai collé sous l'aperçu** : **18 dp** au-dessus (aperçu → bloc Délai, moitié
  des 36 dp intermédiaires) et **40 dp** en dessous (bloc Délai → boutons). Obtenu par
  `ControlPanel Padding="15,18,15,40"`, `RowSpacing="0"` et une marge basse de 40 dp sur
  la ligne Délai (le `RowSpacing` à 0 évite que l'écart s'ajoute aussi sous les
  boutons) ; `ApplyNavigationBarPadding()` aligné.
- Boutons d'action (et leurs libellés) **écartés de la barre de navigation** : marge
  basse du panneau portée à **40 dp** (20 dp à l'origine), la barre système s'ajoutant
  encore via `navBarDp`.

### Modifié — message d'enregistrement : carte translucide + bouton vert
- Picto de succès : **`Resources/Images/valid.png`** (64 dp, `AspectFit`) à la place de
  l'emoji ✅.
- La carte est une **carte blanche à 90 %** (`#E6FFFFFF`, rayon 26 dp) sur un voile
  sombre léger (`#40000000`) **limité à la zone caméra** : le panneau du bas (bloc Délai,
  boutons) reste visible et utilisable.
- Le fond « flouté » par capture d'aperçu (PixelCopy + réduction ×16) a été **retiré** :
  l'image figée donnait un arrêt sur image en très basse définition. Un vrai flou vivant
  est impossible ici, l'aperçu étant un `GLSurfaceView` (surface composée à part, hors de
  portée des effets de flou de la fenêtre).
- Seul le bouton **OK est vert** (`#2E7D32`) ; le titre reste sombre, et passe en rouge
  (`#C62828`) en cas d'échec.
- Le bouton **OK** et la pastille du **nom de fichier** sont des **pilules 100 %
  arrondies** : hauteur 48 dp / rayon 24 dp pour le bouton, 34 dp / rayon 17 dp pour le
  nom (marges internes portées sur le `Border`, contenu centré verticalement).
- La carte **reste affichée jusqu'à l'appui sur OK** : plus de fermeture automatique.
  Si une nouvelle capture se termine avant le clic, l'attente précédente est libérée
  (`TrySetResult`) pour ne pas laisser de tâche orpheline.

### Corrigé — doublon « Vidéo enregistrée … » dans la ligne de statut
- Les messages `Vidéo enregistrée`, `Vidéo sauvegardée` et `Ralenti enregistré` remontés
  par le pipeline ne sont plus affichés dans `StatusLabel` (ils restent dans le journal) :
  ils faisaient doublon avec la carte et restaient collés au bas de l'aperçu.

### Modifié — remplissage du buffer centré
- `BufferLoadingOverlay` (« Remplissage du buffer… », barre et pourcentage) quitte le
  bandeau du bas et revient **au centre de la fenêtre caméra**
  (`VerticalOptions="Center"`, `ZIndex="7"`).
- **Pastille du chronomètre en vert** (`#CC2E7D32`) : c'est le chrono affiché après
  « Démarrer », en haut à droite. La pastille de durée d'enregistrement reste rouge
  (`#CCE53935`) pour distinguer les deux états.

### Modifié — nom des vidéos : « DelayCam - 01 - 18 Decembre 2024.mp4 »
- Nouveau `Platforms/Android/Camera/VideoFileNaming.cs` : préfixe `DelayCam - `, rang de
  la vidéo dans la journée sur deux chiffres, date longue française
  (`18 Decembre 2024`, mois sans accent), extension `.mp4`.
- Le rang est calculé en relisant le dossier `DCIM/Camera` (fichiers
  `DelayCam - NN - <date>`) : aucune capture existante n'est écrasée, même sans heure
  dans le nom. Utilisé par l'encodeur normal **et** par l'encodeur haute cadence
  (suffixe `_ralenti`).
- L'ancien nom (`DelayCam_dd-MM-yy_HH-mm_30fps.mp4`) est abandonné : la cadence n'apparaît
  plus dans le nom, la date longue le rend lisible dans la galerie.

### Modifié — menu FPS : cadences non tenues grisées
- Dans la popup « Fréquence d'images », les cadences que la caméra active ne tient pas
  (`CameraView.MaxSupportedFps`) sont **grisées** : fond `#B0BEC5` et opacité 0,4, contre
  `#455A64` pour la cadence retenue et `#90A4AE` pour les autres cadences disponibles.
- Un appui sur une option grisée **ne fait strictement rien** : aucune cadence appliquée,
  aucun message, et **la popup reste ouverte**. La pastille grisée reste sensible
  (`InputTransparent = false`) pour consommer le toucher — sinon il traversait jusqu'au
  fond de la popup, qui se refermait. Seule une ligne est écrite dans le journal :
  `120 fps ignoré : non pris en charge par cette caméra (max 30 fps)`.
- Légende `FpsPopupHint` (« Grisé : non pris en charge par cette caméra ») affichée
  uniquement quand au moins une option est grisée.
- Les quatre options sont des **pilules 100 % arrondies** : hauteur 48 dp, rayon 24 dp
  (au lieu du rayon 14 dp), libellé centré verticalement.
- Conteneur aligné sur la carte d'enregistrement : fond **`#E6FFFFFF`** (90 %), rayon
  **26 dp**, et voile `#40000000` **limité à la zone caméra** (le panneau du bas reste
  visible), au lieu d'un fond blanc opaque sous un voile à 67 %.
- `UpdateFpsPopupSelection()` est aussi rafraîchi sur `CameraCapabilitiesChanged` : la
  bascule avant/arrière met à jour le grisage sans rouvrir le menu (frontale 30 fps max
  sur le HONOR de test, dorsale jusqu'à 240).

### Corrigé — chrono vert lancé sans mode retard
- **Course** entre `StartDelayedModeAsync` (qui attend le remplissage du buffer, donc un
  `await Task.Delay(délai)`) et `StopDelayedMode()` : appuyer sur « Arrêter » pendant ce
  remplissage rendait la main après l'attente, qui affichait alors le chrono et recréait
  le timer — alors que le bouton était revenu sur `play.png` et que le délai était à 0.
  Résultat : chrono vert qui tourne, picto en idle, aucune image retardée.
- Correctif : **jeton de génération** `_delayedModeGeneration`, incrémenté au démarrage
  et à chaque arrêt. Après le `await`, la suite ne s'exécute que si la génération est
  toujours valide **et** que `_isRunning` est vrai ; sinon on journalise
  « Démarrage du mode différé abandonné (génération N obsolète) » et on sort sans
  toucher au chrono.
- `UpdateTimer` vérifie `_isRunning` à chaque tick : un tick tardif masque le chrono au
  lieu d'afficher une durée.
- **Traces de suivi** ajoutées au journal (catégorie `CameraPage`) :
  `Activation du mode différé (génération N, délai Ns)`,
  `Mode différé activé, chrono démarré (génération N)`,
  `Retour à l'aperçu direct (génération N)`,
  `Démarrage du mode différé abandonné (génération N obsolète)`. En cas de réapparition,
  la séquence des générations dira immédiatement qui a démarré ou arrêté quoi.

### À faire — jamais fonctionnel à ce jour
- **Capture haut débit 120/240 fps** : une session Camera2 « normale » la plafonne à
  30-60 fps. Il faut une `ConstrainedHighSpeedCaptureSession` (le sélecteur de FPS
  reste donc borné et l'effet ralenti dépend du rapport capture/lecture).
- **Miroir de l'aperçu frontal** : l'aperçu n'est pas miroité (cohérent avec le MP4
  enregistré). Option `mirror` disponible mais désactivée.
- **Écriture des logs** : `LogService` écrit le fichier en synchrone (pas de hitch
  visible à 0,5 Hz, mais à passer en file asynchrone).

### À valider sur appareil (réécriture non encore testée en conditions réelles)
- Sens de l'image (rotation capteur + rotation écran).
- Rendu couleur (matrice BT.601 « video range »).
- Fluidité de l'aperçu direct et des délais élevés.
- Lecture/orientation des MP4 enregistrés.

## [0.8.0-beta.1] - 2026-12-18

### Modifié — passage en phase bêta
- Jeu de fonctionnalités considéré comme complet : l'application quitte `alpha`
  pour `beta` (voir la table des segments en tête de fichier). Les éléments encore
  « à faire » ci-dessus sont documentés comme limites, pas comme fonctions cassées.
- Première diffusion à des testeurs choisis : `0.8.0-beta.1`, `versionCode` 800.
- Restent hors périmètre pour cette diffusion : capture haut débit 120/240 fps
  (session contrainte Camera2), miroir de l'aperçu frontal, écriture asynchrone
  des journaux.

### Modifié — identifiant de publication définitif
- `ApplicationId` : `com.companyname.delaycam` → **`com.tlbstudio.gallidelaycam`**,
  fixé lors de la création de la fiche Play (compte « tLB_Studio »). Toute mise à
  jour ultérieure doit conserver cet identifiant.
- Conséquence locale : l'application installée devient une autre application ; la
  version précédente (`com.companyname.delaycam`) doit être désinstallée. Les vidéos
  de `DCIM/Camera` ne sont pas concernées.

### Corrigé — `minSdk` 21 → 24 (exigence Google Play)
- Google Play refuse l'import de toute nouvelle application dont `minSdkVersion`
  est inférieur à 24 (« La protection automatique Play nécessite le SDK 24 ou
  version ultérieure »). `SupportedOSPlatformVersion` passe donc de `21.0` à `24.0`
  (Android 7.0) : les appareils Android 5.0/6.0 ne sont plus supportés.
- README et documentation de publication alignés (`minSdk 24`).

### Ajouté — outillage de publication Google Play
- [`docs/PUBLICATION_GOOGLE_PLAY.md`](docs/PUBLICATION_GOOGLE_PLAY.md) : marche à
  suivre complète (compte développeur, identifiant définitif, clé d'upload, bundle,
  fiche Play, test fermé 12 testeurs / 14 jours, mises à jour, pièges).
- [`docs/POLITIQUE_CONFIDENTIALITE.md`](docs/POLITIQUE_CONFIDENTIALITE.md) : modèle
  de politique de confidentialité (aucune donnée collectée, stockage local) à
  héberger puis à déclarer dans la Play Console.
- `scripts/New-AndroidKeystore.ps1` : génère la clé d'upload (PKCS12, RSA 4096,
  30 ans) et `Signing.props`, en détectant `keytool.exe` (JDK 21 du SDK Android).
- `scripts/Build-AndroidBundle.ps1` : `dotnet publish` en Release, copie du `.aab`
  dans `artifacts\` sous un nom versionné et contrôle `versionCode` / `targetSdk`
  du manifeste généré.
- `Signing.props.example` + import conditionnel dans `Delay Cam.csproj` : les
  builds Release Android sont signés dès que `Signing.props` existe (Debug inchangé).
- `.gitignore` : `Signing.props`, `secrets/`, `artifacts/` (clé et mots de passe
  jamais versionnés).
- Tâche VS Code « dotnet: bundle android (Play) ».
- `scripts\Build-AndroidBundle.ps1 -VersionCode <n>` (+ `AppVersionCodeOverride` dans
  `Directory.Build.props`) : force le `versionCode` d'une mise à jour quand celui déjà
  publié sur Play est plus élevé que le code calculé.
- Le script rafraîchit l'horodatage de `Platforms\Android\AndroidManifest.xml` avant
  le build (le SDK Android met le manifeste en cache et réutilisait sinon l'ancienne
  version) et **échoue** si le bundle produit ne porte pas le `versionCode` attendu.
- `docs/PUBLICATION_GOOGLE_PLAY.md` §13 « Mettre à jour une application déjà
  publiée » : règles (package, clé, versionCode), comment retrouver le package, le
  dernier `versionCode` et l'empreinte de la clé d'upload, cas « clé perdue /
  réinitialisation », envoi pas à pas et erreurs Play courantes.

### Modifié — permissions Android alignées sur les exigences Play
- `WRITE_EXTERNAL_STORAGE` limitée à `android:maxSdkVersion="28"` : au-delà,
  l'application écrit dans `DCIM/Camera` sans permission (cible 36).
- `READ_EXTERNAL_STORAGE` retirée : jamais utilisée par le code (aucune lecture de
  médias d'autres applications).

### Modifié — README réduit à l'essentiel + version anglaise
- `README.md` : ne garde que la présentation, les fonctions, les prérequis, le
  build, la publication Play et les liens (≈ 50 lignes au lieu de 437).
- `README.en.md` : version anglaise courte, liée au README français.
- `docs/DEVELOPPEMENT.md` : récupère le contenu technique détaillé (architecture,
  mémoire/performances, cadences et matériel de test, limites, journaux et
  diagnostic, débogage F5, Hot Reload, maquette Windows, notes OneDrive).

## [0.7.8-alpha.1] - 2026-12-18

### Modifié — l'application s'appelle **GalliDelay Cam**
- Nom affiché partout où l'utilisateur le voit : libellé du lanceur Android
  (`ApplicationTitle`), titre de la fenêtre/du Shell, titre de la page caméra, boîte
  « Infos version », titre du partage de journal, nom dans le journal de démarrage.
- Documentation (README) et configuration de débogage VS Code
  (`GalliDelay Cam — Windows (maquette)`) alignées.

### Conservé volontairement (identifiants techniques)
- `ApplicationId` = `com.companyname.delaycam` : le changer ferait de l'app une
  **nouvelle application** (désinstallation de l'ancienne, perte des réglages et de la
  rotation mémorisée).
- Fichiers de projet `Delay Cam.csproj` / `Delay Cam.slnx`, assembly et espaces de noms
  `Delay_Cam` : les renommer casserait les chemins de `launch.json`, `tasks.json` et
  l'historique git sans aucun bénéfice visible.
- Préfixe des vidéos `DelayCam_…` (convention de nommage des fichiers enregistrés).

## [0.7.7-alpha.1] - 2026-12-18

### Modifié — cadence non prise en charge : message **et** bascule réelle
- Quand la cadence choisie dépasse ce que la caméra tient, l'application :
  1. **affiche le message** (« 240 fps non pris en charge par cette caméra → cadence
     appliquée : 30 fps ») dans le bandeau rouge ;
  2. **bascule réellement la sélection** sur la cadence tenable : le sélecteur FPS et
     l'étiquette du bouton passent à 30 fps (plus de libellé ambigu « 240→30 »).
- Le moteur aligne son intention (`DesiredCaptureFps`) sur la cadence appliquée : sur une
  caméra qui ne sait pas faire de haute cadence, l'app enregistre en temps réel au lieu
  de produire un ralenti artificiel. Sur la dorsale, 240 fps reste accepté → vrai
  ralenti ×8.
- Vérifié sur appareil (frontale, 240 demandés) :
  `240 fps demandés : bascule automatique sur 30 fps` puis `FPS sélectionné: 30` et
  `Cadence : 240 fps souhaités, 30 fps captés`.

## [0.7.6-alpha.1] - 2026-12-18

### Modifié
- **Icône de l'application réduite** : le logo (`Resources/AppIcon/icon.png`) est mis à
  l'échelle **88 %** avec une marge transparente (l'original est conservé dans
  `_backup_icon_original.png`). Le fond bleu de l'icône adaptative reste inchangé.
- **Bouton de bascule caméra déplacé en haut à droite** de la zone d'aperçu (marge
  18 dp), au lieu du bas à droite.
- **Effet verre** sur ce bouton : fond blanc translucide (`#4DFFFFFF`), liseré clair
  1 px (`#80FFFFFF`), ombre portée douce (rayon 16, opacité 0,55) et picto assombri
  pour rester lisible sur fond clair.
  Remarque : il s'agit d'un verre *simulé* (transparence + liseré + ombre). Le flou de
  ce qui est derrière n'est pas réalisable sur une vue unique en MAUI/Android (le flou
  système ne s'applique qu'à une fenêtre entière) ; le rendu est très proche des
  pastilles « glass » d'iOS/Android moderne.

## [0.7.5-alpha.1] - 2026-12-18

### Corrigé / diagnostiqué — saccades dans les ralentis haute cadence
- **Encodeur haute cadence configuré pour sa cadence réelle** : `operating-rate` = cadence
  captée, `priority = 0` (temps réel) et débit porté à **40 Mbit/s** (20 Mbit/s pour
  240 fps était trop juste). Sans ces clés, le codec s'alloue pour un débit vidéo
  classique et laisse tomber des images.
- **Horodatage** : le PTS n'est plus fabriqué à pas fixe quand le codec fournit
  l'horodatage réel de la frame (temps capteur) — il est alors remis à l'échelle du
  ralenti, ce qui transforme une image perdue en micro-pause correcte au lieu d'un saut
  de mouvement. Repli automatique sur l'horodatage synthétique si le codec met 0
  (constaté sur `c2.qti.avc.encoder`).
- **Instrumentation** : journalisation du débit réellement encodé et des interruptions
  (nombre + plus long écart), plus les **capacités du codec** à la taille utilisée
  (`GetSupportedFrameRatesFor`, plage de débit).

### Mesuré (HONOR VKJ-NX9, 1280×720, 240 fps demandés)
- Débit réellement encodé : **≈196 images/s** (393 images / 2 s) → environ **18 % des
  images manquantes**, ce qui correspond aux saccades constatées.
- Le codec met à zéro l'horodatage des frames d'entrée Surface : la compensation
  temporelle exacte est donc impossible sur cet appareil (d'où le repli).
- Conclusion : la perte n'est pas un bug de tampon de l'application mais une limite du
  pipeline matériel à cette cadence/résolution. **120 fps** (×4) reste sous le plafond
  mesuré (196 fps) et doit être parfaitement fluide.

## [0.7.4-alpha.1] - 2026-12-18

### Modifié
- Espacement picto → libellé **réduit de 10 %** (marge haute des libellés : 10 dp → **8 dp**).
  Mesuré sur l'appareil : écart passé de **63 px à 56 px**.

## [0.7.3-alpha.1] - 2026-12-18

### Modifié
- **Espacement des libellés sous les boutons ronds** doublé : marge haute de 10 dp
  ajoutée sur les trois libellés (« Démarrer », « Enregistrer », « 30 fps »).
  Mesuré sur l'appareil : écart picto → texte passé de **29 px à 63 px**.

## [0.7.2-alpha.1] - 2026-12-18

### Corrigé — barres système à la couleur de l'application
- **Barre de navigation Android** (et barre d'état) en **bleu #455A64**, icônes blanches.
  Deux causes empêchaient la couleur du thème de s'appliquer :
  1. le thème défini dans `values/styles.xml` s'appelait `MainTheme` alors que MAUI
     applique **`Maui.MainTheme`** après l'écran de démarrage → les couleurs n'étaient
     jamais prises en compte (sauf sur Android 15+ via `values-v35`) ;
  2. Android 15/16 ajoute un **voile de contraste** (~40 % de noir) par-dessus la
     couleur demandée (`#999999` mesuré au lieu du bleu), voire un assombrissement en
     affichage edge-to-edge.
- Corrections : `Maui.MainTheme` défini dans `values/styles.xml` (`navigationBarColor`,
  `statusBarColor`, `windowLightNavigationBar=false`, `enforceNavigationBarContrast=false`),
  couleurs posées aussi à l'exécution (`Window.SetNavigationBarColor`), et appel par
  réflexion Java de `setNavigationBarContrastEnforced(false)` (absent du binding .NET).
- Vérifié par mesure de pixels sur l'appareil : barre de navigation **#495963** (le bleu
  de l'app tel que capturé) au lieu de `#999999`.

## [0.7.1-alpha.1] - 2026-12-18

### Modifié — états des deux boutons principaux
- Bouton **Démarrer** : en marche, le picto devient **PlaySTOP** (`play_stop.png`) et le
  libellé affiche « Arrêter » ; au repos, retour à `play.png` / « Démarrer ».
- Bouton **Enregistrer** : pendant l'enregistrement, le picto devient **RecSTOP**
  (`rec_stop.png`) et le libellé affiche « **Arrêter** » ; au repos, `rec.png` /
  « Enregistrer ».
- Les deux pictos fournis (`playSTOP.png`, `recSTOP.png`) ont été renommés
  `play_stop.png` / `rec_stop.png` (Resizetizer refuse les majuscules et les rendait
  invisibles à la build) et sont désormais référencés dans `CameraPage.xaml` ;
  `stop.png` n'est plus utilisé.

## [0.7.0-alpha.1] - 2026-12-18

**Capture haute cadence native (120/240 fps réels)** — plus aucun ralenti simulé.

### Ajouté
- **Aperçu en texture externe OpenGL** : la `SurfaceTexture` exigée par le HAL est
  consommée par le rendu (`samplerExternalOES` + `updateTexImage()` sur le thread GL).
  Sans ce consommateur, une SurfaceTexture cesse de recevoir des images.
- Session contrainte haute cadence réellement utilisée : cibles
  **SurfaceTexture + surface d'entrée MediaCodec** (la seule combinaison acceptée par
  le HAL de cet appareil ; un ImageReader, même PRIVATE, renvoie 0 requête).
- Le moteur fournit à la session la `SurfaceTexture` du renderer
  (`HighSpeedSurfaceProvider`), et retente la cadence **souhaitée** après une bascule
  de caméra (la frontale avait ramené la demande à 30 fps).

### Corrigé
- **Muxer de l'encodeur haute cadence** : il ne démarrait jamais, car
  `OutputFormatChanged` n'arrive qu'une fois — avant que l'utilisateur ne lance
  l'enregistrement. Démarrage explicite au moment de l'enregistrement
  (`StartMuxerIfPossible`, idempotent et verrouillé).

### Mesuré sur appareil (HONOR VKJ-NX9, caméra dorsale)
```
[Camera] Création d'une session CONTRAINTE haute cadence (1280x720)
[Camera] Surfaces de la session contrainte : 2 (aperçu + encodeur)
[Probe]  createHighSpeedRequestList → 1 requête(s) (surface encodeur : oui)
[Camera] Capture HAUTE CADENCE démarrée : 1280x720, AE [240-240], 1 requête(s) par rafale
[HS]     +392 images / 2 s  ≈ 196 fps réellement captés
[HS]     Muxer démarré : {frame-rate=240, width=1280, height=720}
[HS]     Ralenti enregistré : …_240fps_ralenti.mp4 (2630 images, ×8)
```
Fichier : **82,5 s de vidéo à 30 fps** pour ~14 s de capture réelle, soit un ralenti
**×6-8 fluide** avec ~200 images uniques par seconde (contre 15 avant).

### Connu
- **Aperçu en mode haute cadence** : rendu par texture externe, à confirmer sur
  appareil (un quad plein écran dédié vient d'être ajouté ; sans lui l'aperçu restait
  noir). La rotation/le cadrage « cover » de ce mode restent à affiner.
- Le mode haute cadence n'a pas de buffer de délai (le flux va directement à
  l'encodeur) : le curseur Délai ne s'applique qu'au mode normal.

## [0.6.2-alpha.1] - 2026-12-18

### Corrigé — le ralenti était perdu, et le fichier est maintenant fluide
- La cadence **souhaitée** (ex. 240) est conservée même quand la capture est ramenée à
  30 fps : c'est elle qui détermine le facteur de ralenti (`DesiredCaptureFps`).
  Auparavant l'UI renvoyait au moteur la valeur recadrée (30), ce qui écrasait
  l'intention → **les vidéos étaient enregistrées à vitesse réelle**.
- Le fichier n'est plus produit à 3-5 fps (saccadé) : il reste à **30 fps** et chaque
  image est écrite **N fois** dans le MP4 (répétition d'échantillons déjà compressés,
  aucun coût d'encodage). Mesuré sur appareil : 240 fps demandés → fichier 30 fps,
  images ×8, **20,5 s de vidéo pour ~5 s captées** (`mvhd` vérifié).
- Étiquette FPS : `240→30 fps` quand la demande est recadrée, et le bandeau rouge
  précise « ralenti ×8 conservé ».
- Nom du fichier : garde la cadence souhaitée (`…_240fps.mp4`) pour être reconnaissable.

### Connu (prochaine étape)
- Le ralenti effectif dépend du débit de traitement (~15 images/s traitées) : ×8 sur
  les images captées ≈ ×4 en temps réel. Un vrai ×8 **fluide** exige des images
  réellement captées à 240 fps (session haute cadence + surface d'entrée d'encodeur).

## [0.6.1-alpha.1] - 2026-12-18

### Modifié — cadences : on bascule au lieu de mentir
- **Bascule automatique** : si la cadence demandée dépasse ce que la caméra retenue
  sait réellement tenir, le moteur la **ramène à la cadence maximale tenable** (30 fps
  pour l'instant, la session haute cadence restant désactivée) et prévient l'UI
  (`CaptureFpsAdjusted`) : l'étiquette FPS et la sélection sont mises à jour en
  conséquence. Journal : `240 fps non tenables : bascule sur 30 fps`.
- La cadence demandée **ne pilote plus le choix de la caméra** : demander 240 fps
  faisait basculer sur la frontale (« Aucune caméra n'expose 240 fps → repli sur la
  caméra frontale »), ce qui surprenait. La caméra choisie (ou la dernière utilisée)
  est conservée, seule la cadence est ajustée.
- **Un seul message pour ce cas** : le bandeau rouge (« 240 fps non pris en compte →
  bascule sur 30 fps ») remplace le message blanc sur l'aperçu, qui n'est plus émis
  pour les limitations de cadence (il reste utilisé pour les autres statuts).
- Le bandeau se masque automatiquement après 6 s.

### Corrigé
- **Copie d'aperçu** (`DownscaleToI420`) : même traitement que la copie d'encodage —
  lecture d'un plan entier en un seul accès JNI puis échantillonnage managé, au lieu
  d'un accès par ligne (verrou de buffer graphique).
- Fichiers `fps - Copie.png`, `play - Copie.png`, `rec - Copie.png`, `stop - Copie.png`
  retirés de `Resources/Images` : leurs noms invalides (majuscules, espaces) faisaient
  échouer la build Windows (Resizetizer). Copies conservées dans
  `%TEMP%\DelayCam_quarantaine`.

### Connu (prochaine étape)
- Débit d'enregistrement réel ~14-25 images/s alors que la capture est à 30 fps : la
  copie pleine résolution (26-38 ms) et la copie d'aperçu saturent le thread de
  capture. Le vrai 240 fps — et un enregistrement à 30 fps sans perte — passent par la
  **session haute cadence + surface d'entrée d'encodeur** (le HAL l'accepte, mesuré),
  qui supprime toute copie CPU.

## [0.6.0-alpha.1] - 2026-12-18

**L'enregistrement fonctionne enfin**, l'aperçu ne se fige plus, et la cadence non
tenue est signalée.

### Corrigé — cause racine de « l'enregistrement ne marche pas »
- **La copie pleine résolution de l'image caméra coûtait ~700 ms par frame 720p**
  (`copie encodage 1280x720 : 775 ms` mesuré sur l'appareil). Elle s'exécutait sur le
  thread de capture : le HAL cessait de livrer des frames (capture mesurée à
  2-5 fps), l'aperçu se figeait dès le début de l'enregistrement et l'encodeur ne
  recevait qu'une frame toutes les 0,7 s (MP4 de 4 images, illisible).
  → `YuvFrameCopy.CopyToI420` lit désormais **chaque plan en un seul accès JNI**
  (au lieu d'un accès par ligne, chaque accès verrouillant le buffer graphique) et
  réarrange en mémoire managée : **26-38 ms par frame**.
  Résultat mesuré : capture **maintenue à 30 fps** pendant l'enregistrement,
  **77 frames encodées, 0 droppée**, MP4 de **1,39 Mo** valide (`ftyp` + `moov`).
- Encodeur : entrée écrite dans le **tampon brut I420** quand sa capacité correspond
  exactement à la frame (cas Qualcomm) ; `getInputImage()` n'est plus utilisé que si
  un padding de ligne l'exige (il perturbait le codec : 4-6 frames acceptées puis
  plus aucune sortie).
- Taille déclarée à `queueInputBuffer` = taille réelle du tampon (plus de
  `offset and size goes beyond the capacity`).
- **Plus d'attente active** dans la boucle d'encodage (`DequeueInputBuffer` avec
  10 ms de délai, frame abandonnée après 500 ms si le codec n'accepte rien) : le
  thread d'encodage ne prend plus 100 % d'un cœur.
- Le libellé transitoire « … en cours d'ouverture » est effacé dès que le flux
  démarre (y compris après une bascule de caméra).
- Diagnostic : codec retenu + formats couleur supportés, état de la boucle
  d'encodage chaque seconde (frames/drops/file/pool), coût de la copie d'encodage.

### Modifié
- **Orientation de la caméra dorsale** : la correction de 180° ajoutée
  précédemment retournait l'image (la formule Camera2 capteur ± écran donnait déjà
  le bon sens). Les deux caméras partent maintenant de **0°**, et le menu
  Diagnostic propose des valeurs **explicites 0/90/180/270°**, **persistées** entre
  deux lancements (le montage du capteur varie d'un modèle à l'autre).
- L'indication d'orientation du MP4 suit la correction d'aperçu (vidéo et aperçu
  orientés pareil).

### Ajouté
- **Avertissement de cadence non tenue** : le moteur relève la cadence maximale
  réellement exposée par le capteur actif (`MaxSupportedFps` : 240 fps en dorsale,
  30 fps en frontale sur le HONOR VKJ-NX9) et le journalise
  (`Cadence maximale de cette caméra : 30 fps (haute cadence 0 fps, plages AE 30 fps)`).
  Si l'utilisateur demande plus, un bandeau rouge apparaît sur l'aperçu
  (« 240 fps non pris en charge : cette caméra plafonne à 30 fps ») et le message
  est aussi remonté par le moteur. La valeur est recalculée à chaque bascule de
  caméra.

## [0.5.2-alpha.1] - 2026-12-18

Documentation du designer visuel, après une confusion prévisible.

### Corrigé
- README : la procédure « MAUI Designer » est désormais sans ambiguïté —
  l'extension est **Visual Studio uniquement** (aucun designer XAML n'existe dans
  VS Code : « Ouvrir avec… » n'y proposera jamais que *Text Editor*), il faut
  ouvrir le **`.xaml`** et non son code-behind **`.xaml.cs`** (le designer n'est
  enregistré que pour l'extension `.xaml`), et la **solution** (`Delay Cam.slnx`)
  doit être ouverte dans Visual Studio.
- Ajout de la marche à suivre en cas d'absence de l'entrée dans *Ouvrir avec…*
  (vérifier l'activation dans *Gérer les extensions*, redémarrer VS, essayer une
  solution `.sln` classique si le format `.slnx` pose problème).

## [0.5.1-alpha.1] - 2026-12-18

Outillage de l'interface.

### Ajouté
- Extension **MAUI Designer** (GMPrakhar, beta gratuite) installée dans
  **Visual Studio 2026 Community** : designer WYSIWYG du XAML (glisser-déposer,
  poignées de redimensionnement, panneau de propriétés) qui **réécrit le fichier
  XAML**. Ouverture par clic droit sur un `.xaml` → *Ouvrir avec… → MAUI Designer*.
- Tâche VS Code **`Lancer la maquette Windows`** : rouvre la fenêtre de maquette en
  un clic, sans débogueur.
- README : pourquoi une fenêtre de maquette « disparaît » (application Windows
  normale : fermeture, arrêt du debug, build qui réécrit l'exécutable — rien à voir
  avec un plantage) et mode d'emploi du designer.

## [0.5.0-alpha.1] - 2026-12-18

Travailler l'interface **sur PC**, sans téléphone branché.

### Ajouté
- **Cible Windows de maquette** (`net10.0-windows10.0.19041.0`) : le même XAML,
  dans une fenêtre aux proportions du téléphone (412 × 915). L'aperçu caméra y est
  remplacé par un substitut visuel (`DelayedCameraViewHandler`, bloc `#elif WINDOWS`),
  le pipeline Camera2/MediaCodec/GL restant Android-only.
  → Hot Reload XAML instantané sur PC, XAML Live Preview et
  Arbre visuel/propriétés en direct dans Visual Studio.
- Configuration de débogage VS Code **`Delay Cam — Windows (maquette)`** (débogueur
  `coreclr`) + tâche `dotnet: build windows (Debug)`.
- **README § maquette Windows** : lancement, apports, limites, et le point de
  vérité sur l'absence d'éditeur visuel pour MAUI (demande close « out of scope »
  par Microsoft ; alternatives : XAML Live Preview, arbre visuel, extension tierce
  MAUI Designer en beta).

### Corrigé
- **Défaut de conception corrigé** : hors Android, `DelayedCameraView` typait son
  handler en `object`, donc **aucun appel ne compilait** sur iOS/MacCatalyst/Windows
  (le projet ne pouvait pas être compilé pour une autre cible qu'Android). Un
  contrat commun `IDelayedCameraHandler` remplace ce cast ; Android l'implémente
  réellement, Windows/iOS/autres fournissent des implémentations neutres.
- Version Windows : `ApplicationDisplayVersion` reçoit la forme numérique nue
  (`0.5.0`), WinUI refusant un suffixe pré-version dans l'identité du paquet.

## [0.4.4-alpha.1] - 2026-12-18

Outillage : itérer sur l'interface **pendant que l'app tourne**, sans redéploiement.

### Ajouté
- **Hot Reload XAML et C#** opérationnel sur l'appareil, dans VS Code comme dans
  Visual Studio :
  - `MauiXamlInflator` devient conditionnel (`Delay Cam.csproj`) : `Runtime` en
    Debug (seul mode où le XAML peut être réinjecté à chaud — `XamlC` l'interdit),
    `SourceGen` conservé en Release.
  - `.vscode/settings.json` : `dotnet.debug.hotReloadXAML`,
    `csharp.experimental.debug.hotReload` (désactivé par défaut dans l'extension
    C#) et `csharp.debug.hotReloadOnSave` activés.
- **README § Hot Reload** : procédure pas à pas (VS Code, Visual Studio), ce qui ne
  passe pas à chaud, et les pièges propres à une app caméra (handler natif,
  points d'arrêt dans le thread de capture, anneau de délai non vidé).

### Corrigé
- Les 16 fichiers `.cs` sont désormais en **UTF-8 avec BOM**. Sans BOM, le Hot
  Reload XAML échoue sans le moindre message d'erreur.
- Le libellé transitoire « Caméra frontale/arrière en cours d'ouverture (N fps) »
  restait affiché **en permanence** par-dessus l'aperçu une fois le flux démarré.
  Il est maintenant effacé à la réception de `PreviewReady` (donc aussi après une
  bascule de caméra).

## [0.4.3-alpha.1] - 2026-12-18

Enregistrement enfin exploitable + percée sur la haute cadence.

### Corrigé (critique)
- **Format de couleur de l'encodeur** : `0x7F000789` était utilisé en croyant que
  c'était `COLOR_FormatYUV420Flexible`, alors que cette valeur est
  **`COLOR_FormatSurface`** (0x7F000789) — la vraie valeur flexible est
  **0x7F420888**. L'`Image` d'entrée de l'encodeur était donc inexploitable et les
  fichiers produits étaient illisibles. C'est la cause réelle du « MP4 illisible ».

### Percée (haute cadence)
Sessions contraintes testées sur l'appareil, résultats mesurés :

| Cibles de la session | Rafale (`createHighSpeedRequestList`) |
|---|---|
| `ImageReader` YUV_420_888 | ❌ 0 requête |
| `SurfaceTexture` seule | ❌ 0 requête |
| `SurfaceTexture` + **surface d'encodeur MediaCodec** | ✅ **1 requête** → « Capture HAUTE CADENCE démarrée : 1280×720, AE [240-240] » |
| `ImageReader` PRIVATE + surface d'encodeur | ❌ 0 requête |

⇒ Le HAL Honor n'accepte la rafale que si la cible inclut une **surface d'encodeur
MediaCodec** (`createInputSurface`) **et** une `SurfaceTexture`.

### Ajouté
- `HighSpeedSurfaceEncoder` : encodeur H.264 alimenté par la caméra via sa Surface,
  avec **ré-estampillage** des échantillons (1/playbackFps) pour produire un vrai
  ralenti (240 → 30 fps = ×8) et finalisation MP4 propre.
- Journalisation du résultat de `createHighSpeedRequestList` (nombre de requêtes).

### Limite restante (étape suivante)
Une `SurfaceTexture` non consommée cesse de recevoir des images : il faut
`updateTexImage()` **sur un contexte OpenGL** (texture externe `samplerExternalOES`).
La haute cadence est donc laissée **désactivée** (`EnableHighSpeedCapture = false`)
en attendant l'aperçu en texture externe, qui débloquera le vrai 120/240 fps —
et supprimera au passage la latence d'aperçu actuelle (~150 ms).

## [0.4.2-alpha.1] - 2026-12-18

Stabilisation : plus de tentative haute cadence, ralenti par timestamps uniquement.

### Corrigé
- **60 fps : aucune image**, **120/240 fps : aperçu sacadé**, **vidéo 240 illisible** —
  même cause : la session contrainte haute cadence, refusée par le HAL Honor,
  provoquait des redémarrages en boucle du pipeline, et l'enregistrement pouvait
  démarrer pendant un redémarrage (aucune frame écrite → MP4 sans piste lisible).
  La haute cadence est maintenant **désactivée** (`EnableHighSpeedCapture = false`) :
  capture en mode normal (30 fps, fluide), ralenti obtenu à l'encodage.
- Changement de cadence : **plus aucun redémarrage** du pipeline (seule la cadence
  de lecture du fichier change) → plus d'à-coups en passant 30 → 60 → 120 → 240.
- Enregistrement : si **aucune image** n'a été encodée, le fichier est supprimé et
  une erreur claire est remontée (fini les fichiers illisibles).
- Plancher de cadence de lecture abaissé à 5 fps : à partir de 30 fps captés,
  240 demandés donnent un ralenti ×6 lisible.

### Ajouté
- **Réglage de l'orientation de l'aperçu** : appui sur la ligne de statut →
  *Diagnostic* → **« Rotation de l'aperçu (+90°) »**. Chaque appui tourne de 90° et
  journalise la valeur (`Correction d'orientation (arrière) = N°`), à me communiquer
  pour la figer par défaut. La dorsale démarre à 180°, la frontale à 0°.

### Note
- Le vrai 240 fps reste inaccessible sur cet appareil (HAL) : la capture plafonne à
  30 fps et le ralenti est un ralenti « par timestamps » (mouvement non plus fluide,
  mais rendu ralenti).

## [0.4.1-alpha.1] - 2026-12-18

Sélection manuelle de la caméra + orientation dorsale + ralenti garanti.

### Ajouté
- **Bouton de bascule caméra** (bas-droite de la zone de capture, pastille blanche
  semi-transparente `#66FFFFFF`, glyphe deux flèches). Chaque appui passe à la
  caméra suivante exposée par le système ; le pipeline est recréé et le rendu se
  réoriente automatiquement. Le choix manuel reste prioritaire sur la sélection
  automatique (sauf s'il ne sait pas produire la cadence demandée).
- `CameraChanged` (moteur → handler) pour répercuter orientation/face au rendu.

### Corrigé
- **Caméra dorsale affichée à l'envers** : ajout d'une correction de 180° appliquée
  au rendu quand la caméra n'est pas frontale (`PreviewRotationOffset`), journalisée.
- **Ralenti garanti même sans haute cadence** : la cadence de lecture du fichier est
  calculée à partir de la cadence **mesurée** et du facteur demandé, avec un plancher
  de 10 fps. Exemple mesuré 30 fps + demande ×8 → fichier lu à 10 fps (ralenti ×3)
  au lieu d'une vidéo à vitesse normale.
- `_measuredFps` remis à zéro à chaque arrêt (plus de valeur périmée au démarrage
  d'un enregistrement).

## [0.4.0-alpha.1] - 2026-12-18

Haute cadence 120/240 fps : capacités matérielles réelles, sélection de caméra,
session contrainte — et blocage constructeur documenté.

### Constat matériel mesuré (HONOR VKJ-NX9, Android 17 / API 37)
| Caméra | Face | Niveau | Haute cadence |
|---|---|---|---|
| 0 | arrière | FULL | 1280×720 et 1920×1080 : [30-120] [60-120] [120-120] [30-240] [60-240] [240-240] |
| 1 | **frontale** (utilisée jusqu'ici) | FULL | **aucune** |
| 2 | arrière | FULL | aucune |
| 3 | arrière | FULL | haute cadence disponible |

Conclusion : **120/240 fps est physiquement possible sur les caméras arrière**, pas
sur la frontale. Le chemin Camera2 standard reste néanmoins refusé par le HAL de ce
modèle (voir « Bloquant »).

### Ajouté
- Détection + journalisation des configurations haute cadence par caméra
  (`getHighSpeedVideoSizes` / `getHighSpeedVideoFpsRangesFor`).
- **Sélection de caméra selon la cadence** : frontale en priorité à ≤ 30 fps, sinon
  caméra capable de la cadence demandée (donc arrière sur ce téléphone).
- Session contrainte (`createConstrainedHighSpeedCaptureSession`) + rafale
  (`createHighSpeedRequestList` / `setRepeatingBurst`), template RECORD,
  stabilisation vidéo désactivée.
- Interrogation des capacités de l'encodeur H.264 (`MediaCodecList` +
  `VideoCapabilities.GetSupportedFrameRatesFor`) pour choisir une taille d'encodage
  tenant la cadence (repli 1×, 2×, puis 640×360).
- Chemin de copie YUV en bloc (ligne par ligne) — indispensable à 240 fps.
- Repli de la plage AE sur la plage maximale quand la cadence demandée n'existe pas
  (auparavant la clé restait vide → le matériel tombait à ~15 fps).

### Bloquant constaté (limitation constructeur)
- Session contrainte + `ImageReader` YUV_420_888 → **0 frame** (format non accepté).
- Session contrainte + `SurfaceTexture` → session acceptée, puis :
  ```
  CameraConstrainedHighSpeedCaptureSessionImpl: supportBatchmodeScene is invalid.
  CameraConstrainedHighSpeedCaptureSessionImpl: Request list size is: 0 … FpsRange is: [240, 240]
  IllegalArgumentException: High speed request list must not be empty
  ```
  Le HAL HONOR refuse la construction de la rafale : 120/240 fps **non exploitables**
  via Camera2 sur cet appareil.
- Repli automatique en mode normal (une seule fois, pas de boucle de redémarrage)
  avec message explicite dans l'UI et le journal.

### Pistes non implémentées
- Surface `MediaCodec.createInputSurface()` dans la session contrainte (certains HAL
  n'acceptent que les surfaces d'encodage, jamais les SurfaceTexture).
- Chemin constructeur « superbuffer » / profil caméscope haute vitesse
  (`CamcorderProfile`), qui est celui utilisé par l'application photo native.
- Vérifier 60 fps en mode normal sur la caméra arrière (plages AE à contrôler).

## [0.3.3-alpha.1] - 2026-12-18

Caméra qui ne repartait pas après un passage en arrière-plan.

### Corrigé
- **Aperçu noir au retour d'arrière-plan** : Android révoque l'accès caméra des
  applications non visibles. Le moteur recevait `OnDisconnected`, fermait le device
  et ne rouvrait jamais : il fallait tuer l'app pour retrouver la caméra.
  Désormais la caméra est **libérée explicitement sur `OnStop`** et **rouverte sur
  `OnResume`** (cycle de vie Android relié via `ConfigureLifecycleEvents`).
- `OnDisconnected` / `OnError` / exception de démarrage déclenchent une
  **récupération automatique** : jusqu'à 5 tentatives avec backoff
  (400/1200/2500/4000 ms), compteur remis à zéro dès qu'une frame arrive.

### Ajouté
- Séparation **intention / état** : `Start()`/`Stop()` pilotent `_shouldBeRunning`,
  `StopCore(reason)` ferme le matériel sans perdre l'intention de l'utilisateur.
- **Watchdog** dans le heartbeat : aucune frame pendant > 3 s alors que la caméra
  est censée tourner → `ERROR` dans le journal + récupération (couvre les appareils
  qui n'émettent pas de callback de déconnexion).
- Aucune tentative de réouverture tant que l'application est en arrière-plan
  (`_appInBackground`) : la réouverture est différée au retour, pas de boucle d'échecs.
- Journalisation du **cycle de vie** (`[Lifecycle]`) : OnStart / OnResume / OnPause /
  OnStop / OnDestroy, suspension et reprise du moteur, avec l'état interne
  (intention, running, device).

### État de la vérification
- Compilation : 0 erreur, 0 avertissement ✅
- **Test arrière-plan → retour non terminé** : le téléphone s'est déconnecté du port
  USB pendant la manipulation (`adb: protocol fault … connection reset`). À rejouer :
  lancer l'app (F5), attendre l'aperçu, touche Accueil, attendre ≥ 30 s (écran
  verrouillé de préférence), revenir dans l'app, puis vérifier dans le journal la
  séquence `[Lifecycle] OnStop` → `Fermeture de la caméra (mise en arrière-plan)` →
  `[Lifecycle] OnResume` → `Retour au premier plan : réouverture` →
  `Première frame exploitable`.

## [0.3.2-alpha.1] - 2026-12-18

Correctif de l'écran noir + outillage de débogage VS Code.

### Corrigé
- **Écran noir au démarrage (cause identifiée par les journaux)** : `OnAppearing`
  appelait `DelayedCameraView.Start()` **avant** que MAUI n'attache le handler
  (`+850 ms` contre `+1190 ms`). `Handler` était donc `null`, l'appel ne faisait rien
  et la caméra n'était jamais ouverte (aucune ligne `[Camera]`, GL tournait sur un
  buffer vide). La demande de démarrage est désormais mémorisée
  (`StartRequested`) et rejouée depuis `ConnectHandler`.
- `YuvFrameCopy.Describe` est capturé **avant** la lecture des plans (sinon le
  `remaining` journalisé reflétait la position laissée par la copie précédente).

### Ajouté
- Débogage **F5 dans VS Code** : `.vscode/launch.json` (débogueur `maui`),
  `.vscode/tasks.json` (build Android Debug/Release + adb) et
  `.vscode/settings.json` (chemins réels du SDK Android et du JDK 21).
- Message d'erreur explicite si `Start()` est appelé sans handler, et si le moteur
  caméra est indisponible au moment du démarrage.

### Vérifié sur appareil (HONOR VKJ-NX9, Android 17 / API 37)
- `1280x720` supporté en YUV_420_888, plages AE `[10-10] [15-15] [24-24] [10-30] [30-30]`,
  plage `[30-30]` retenue.
- Capture réelle 29-30 fps, `copieKO=0`, buffer se remplit (126/455 en 10 s),
  GL : 120 draws / 30 uploads par 2 s, `sansFrame=0`, première frame affichée à +643 ms.

## [0.3.1-alpha.1] - 2026-12-18

Environnement de diagnostic complet + durcissement du réglage de cadence.

### Ajouté
- **`AppLog`** : journalisation asynchrone (file + thread dédié, flush 200 ms) avec
  horodatage, temps écoulé, gravité, catégorie et **nom du thread**. Sortie triple :
  fichier de session, `logcat` (tag `DelayCam`) et `Debug`.
- **Capture de crash** : `AppDomain`, `TaskScheduler` et
  `AndroidEnvironment.UnhandledExceptionRaiser` → la trace est écrite et vidée sur
  disque avant la mort du processus.
- **Contexte d'exécution** journalisé au démarrage (version, appareil, API, écran, runtime).
- **Heartbeat** toutes les 2 s : compteurs et jauges du pipeline
  (`capture / stockées / copieKO / ring / GL draws / uploads / sansFrame / delta / encodage`),
  plus le temps d'apparition de la 1re frame et du 1er draw. Une seule ligne permet de
  savoir si le problème est en capture, dans le buffer, en OpenGL ou à l'encodage.
- **Instrumentation détaillée** : capacités caméra (tailles YUV supportées, plages AE
  disponibles, orientation capteur), création de session, démarrage de la capture
  continue, contexte OpenGL (vendor/renderer/version), programme GL et **localisations
  d'attributs/uniformes**, taille de surface, transformations, première frame affichée,
  écarts de délai, encodage (format de sortie, EOS, frames droppées).
- **Diagnostic embarqué** : appui sur la ligne de statut → afficher / copier les logs,
  partager le fichier de log, voir la version. Permet de récupérer un rapport sans câble.
- `PipelineStats` (compteurs thread-safe partagés entre capture et rendu).
- `YuvFrameCopy.Describe(image)` : dimensions + `rowStride`/`pixelStride` par plan,
  utilisé pour diagnostiquer une image inexploitable.

### Modifié
- **Plage de FPS AE** : elle est désormais choisie parmi les plages réellement
  exposées par le capteur. Si aucune ne contient la cadence demandée, le réglage est
  **ignoré** (au lieu de forcer une plage inexistante, ce qui pouvait figer le flux).
- La ligne de statut de l'UI n'est plus rafraîchie toutes les 2 s par les statistiques
  (elles vont dans le journal).
- `LogService` devient une façade sur `AppLog` (même API pour les appelants).

### Corrigé
- Les erreurs OpenGL et l'absence de frames sont maintenant remontées à l'utilisateur
  (ligne de statut + journal) au lieu d'un écran noir silencieux.

## [0.3.0-alpha.1] - 2026-12-18

Réécriture profonde du pipeline image. L'interface graphique et la structure MAUI
sont conservées.

### Modifié
- **Capture** : `CameraEngine` (Camera2 + `ImageReader` YUV_420_888 1280×720) sur un
  `HandlerThread` dédié. Les frames ne transitent plus par le thread UI.
- **Buffer de délai** : `DelayFrameRing`, buffer circulaire à capacité fixe, frames
  I420 640×360 préallouées (≈ 150 Mo, ~15 s de délai à 30 fps). Sélection de la frame
  par recherche binaire sur horodatages monotones, aucune allocation par frame.
- **Rendu** : `GlDelayPreviewView` + `PreviewRenderer` (OpenGL ES 2.0, 3 textures
  LUMINANCE, shader YUV→RGB, rotation et cadrage « cover » côté vertices). Suppression
  du chemin `YuvImage` → JPEG → `BitmapFactory` → `Canvas.LockCanvas`.
- **Enregistrement** : `VideoEncoder` (MediaCodec `COLOR_FormatYUV420Flexible` +
  `GetInputImage`), pool de buffers borné + back-pressure, EOS propre, hint
  d'orientation issu du capteur.
- **UI** : `CameraPage` ne gère plus l'image ; le slider de délai est borné à la
  capacité réelle du buffer ; « Arrêter » revient à l'aperçu direct sans fermer la
  caméra.
- **Versionnement** : version unique dans `Directory.Build.props`, `versionCode`
  dérivé, ce journal.

### Corrigé
- Lag de l'aperçu (35-60 ms de CPU par image affichée → quelques ms de GPU).
- Consommation mémoire non bornée du buffer (396 Mo à 5 s, ~8 Go à 240 fps).
- Couleurs faussées à l'enregistrement (NV21 fourni à un encodeur NV12).
- Image inclinée sur les appareils à `RowStride` ≠ largeur.
- Rotation 270° codée en dur (aperçu et MP4).
- FPS de capture forcé à `[fps,fps]` sans vérification du matériel.
- Double souscription à `StatusChanged` (XAML + code).

### Supprimé
- `Platforms/Android/DelayedCameraSurfaceView.cs` (ancien buffer + rendu canvas).
- `Platforms/Android/VideoRecordingService.cs` (ancien encodeur).
- `Delay_Cam/Platforms/Android/Graphics.cs` (stub inutilisé).

### Connu
- L'aperçu 640×360 est volontairement plus doux qu'un flux 720p : compromis mémoire
  pour tenir ~15 s de délai.

## [0.1.0] - 2026-12-17

### Ajouté
- Version initiale du dépôt : pipeline `ImageReader` NV21 → buffer `ConcurrentQueue`
  → JPEG → `Bitmap` → `SurfaceView` (canvas logiciel), encodage MediaCodec,
  page MAUI complète (délai, FPS, overlays, logs).
