# Publier GalliDelay Cam sur Google Play

Marche à suivre de bout en bout pour déposer l'application sur un compte Google
Play : préparation du projet, clé de signature, construction du bundle, création
de la fiche, tests obligatoires et mise en production.

> [!IMPORTANT]
> Deux décisions sont **irréversibles** une fois la première version publiée :
> l'`ApplicationId` (§2) et la clé d'upload (§4). Les traiter avant tout envoi.
>
> **Application déjà publiée sur le compte ?** Ne pas changer l'identifiant : voir
> la procédure de mise à jour en **§13**.

---

## 1. État des lieux du projet

| Point | État |
|---|---|
| Format envoyé à Play | **AAB** (Android App Bundle) produit par `scripts\Build-AndroidBundle.ps1` |
| Cible API | `targetSdk 36` — conforme à l'exigence Play depuis le 31/08/2026 |
| API minimale | `minSdk 24` (Android 7.0) — minimum exigé par Play pour toute nouvelle application ; architecture 64 bits incluse |
| `versionName` | lue dans `Directory.Build.props` (source de vérité) |
| `versionCode` | calculé : `Majeure*10000 + Mineure*100 + Patch` → `0.9.0` = **900** ; forçable avec `-VersionCode` (§13.4) |
| Signature | `Signing.props` + magasin de clés (à créer, §4) — une app déjà publiée exige **sa** clé (§13.3) |
| Identifiant | `com.tlbstudio.gallidelaycam` — **définitif** (fixé à la création de la fiche Play) |
| Politique de confidentialité | publiée par GitHub Pages : <https://adrienga-prog.github.io/delay-cam/> (`docs/privacy.html`, §7) |

Permissions réellement demandées :

- `CAMERA` (permission normale, aucune justification particulière exigée) ;
- `WRITE_EXTERNAL_STORAGE` **limitée à `maxSdkVersion=28`** : au-delà, l'application
  crée ses propres fichiers dans `DCIM/Camera` sans permission. Aucune permission
  de stockage « sensible » (`MANAGE_EXTERNAL_STORAGE`, `READ_MEDIA_*`) ;
- `INTERNET` / `ACCESS_NETWORK_STATE` : héritées du modèle MAUI, utilisées par le
  débogueur et le Hot Reload. L'application n'effectue **aucune** connexion sortante.

---

## 2. Choisir l'identifiant définitif (avant tout envoi)

> [!WARNING]
> **Application déjà publiée ?** Ne rien changer ici : l'`ApplicationId` doit rester
> exactement celui de la fiche Play existante. Passer directement au **§13**.

L'`ApplicationId` est l'identité permanente de l'application sur Play et sur
l'appareil. **Il ne peut plus être modifié après la première publication** : le
changer ensuite crée une application différente (nouvelle fiche, installations
perdues).

```xml
<!-- Delay Cam.csproj -->
<ApplicationId>com.galli.gallidelaycam</ApplicationId>
```

Règles et conseils :

- format inversé `com.<éditeur>.<produit>`, uniquement lettres, chiffres et `.` ;
- éviter `com.companyname.*` et `com.example.*`, ainsi que tout segment pouvant
  être confondu avec une marque existante ;
- ne pas réutiliser un identifiant déjà publié par quelqu'un d'autre ;
- après modification, l'application installée sur le téléphone devient une
  **autre** application : la désinstaller manuellement (les réglages internes sont
  perdus, les vidéos de `DCIM/Camera` restent).

Penser à l'inscrire dans le `CHANGELOG.md` (changement visible : nouvel identifiant).

---

## 3. Compte développeur Google Play

1. Créer le compte sur <https://play.google.com/console> (frais d'inscription
   uniques de 25 USD, valables à vie).
2. Renseigner l'identité : nom, adresse, téléphone, pièce d'identité et
   justificatif d'adresse. Compte **personnel** ou **organisation** (une
   organisation exige un numéro D-U-N-S).
3. **Validation d'appareil** (comptes personnels récents) : Play Console >
   Accueil > « Confirmer que vous avez accès à un appareil mobile Android », puis
   scanner le QR code avec l'application *Play Console* sur un téléphone physique
   Android 10+ non rooté.
4. **Test obligatoire** : un compte **personnel** créé après le 13/11/2023 ne peut
   pas publier en production sans un **test fermé d'au moins 12 testeurs opt-in en
   continu pendant 14 jours**. Les comptes « organisation » en sont dispensés.
   Lancer ce test tôt (§8) : c'est le délai le plus long du parcours.

---

## 4. Créer la clé d'upload (une seule fois)

```powershell
powershell -ExecutionPolicy Bypass -File scripts\New-AndroidKeystore.ps1
```

Le script :

- détecte `keytool.exe` (JDK 21 du SDK Android, `JAVA_HOME`, JDK installés) ;
- crée `secrets\upload.keystore` (PKCS12, RSA 4096, validité 30 ans) ;
- demande les deux mots de passe (saisie masquée) ;
- écrit `Signing.props` à la racine, importé automatiquement par
  `Delay Cam.csproj` pour les builds **Release Android** uniquement ;
- vérifie que la clé est lisible et affiche son empreinte SHA-256.

Équivalent manuel :

```powershell
& 'C:\Program Files\Android\openjdk\jdk-21.0.13.1\bin\keytool.exe' -genkeypair -v `
  -storetype PKCS12 -keystore secrets\upload.keystore -alias gallidelay-upload `
  -keyalg RSA -keysize 4096 -validity 10950 `
  -dname "CN=GalliDelay Cam, OU=Android, O=Galli, C=FR"
```

Puis recopier les valeurs dans `Signing.props` (modèle : `Signing.props.example`).

> [!CAUTION]
> - `Signing.props`, `secrets\` et `artifacts\` sont **ignorés par Git** : ne jamais
>   committer la clé ni les mots de passe, ne jamais les laisser dans un dossier
>   partagé ou synchronisé publiquement.
> - **Sauvegarder** le `.keystore`, l'alias et les mots de passe hors du PC
>   (gestionnaire de mots de passe + copie hors ligne). Perdus, plus aucune mise à
>   jour n'est possible sans réinitialisation de la clé d'upload (1 à 2 jours
>   ouvrés, et seulement avec Play App Signing activé).
> - Ne **jamais** relancer le script avec `-Force` après la première publication :
>   toutes les versions suivantes doivent être signées avec la même clé.
> - La Play Console active automatiquement **Play App Signing** : Google conserve la
>   clé de signature finale, la clé locale n'est que la « clé d'upload ».

---

## 5. Construire le bundle

```powershell
powershell -ExecutionPolicy Bypass -File scripts\Build-AndroidBundle.ps1
```

Le script vérifie `Signing.props` et la présence du magasin de clés, publie en
Release, puis affiche :

```
Version : 0.8.0-beta.1 (versionCode 800)
Bundle prêt :
  ...\artifacts\GalliDelayCam-0.8.0-beta.1-vc800.aab
  29,0 Mo
  manifeste : versionCode=800, versionName=0.8.0-beta.1, minSdk=21, targetSdk=36
```

Commande équivalente (sans copie dans `artifacts\`) :

```powershell
dotnet publish "Delay Cam.csproj" -f net10.0-android -c Release -p:AndroidPackageFormat=aab
```

Contrôle de signature avant l'envoi :

```powershell
& 'C:\Program Files\Android\openjdk\jdk-21.0.13.1\bin\jarsigner.exe' -verify -certs `
  artifacts\GalliDelayCam-0.8.0-beta.1-vc800.aab
```

Un certificat auto-signé (`self-signed`) est normal. Play refuse en revanche un
bundle signé avec la **clé de débogage** (`CN=Android Debug`).
---

## 6. Créer l'application dans la Play Console

1. **Toutes les applications > Créer une application** :
   - nom : `GalliDelay Cam` ;
   - langue par défaut : Français ;
   - type : Application ; gratuit.
2. Remplir **Tableau de bord > Configurer votre application** :

| Écran | Réponse adaptée à cette application |
|---|---|
| Accès à l'application | Toutes les fonctionnalités sont accessibles sans compte ni restriction |
| Annonces | L'application ne contient pas d'annonces |
| Classification du contenu | Questionnaire IARC : application utilitaire photo/vidéo, aucun contenu sensible |
| Public cible | 18 ans et plus (aucune fonction destinée aux enfants) |
| Sécurité des données | **Aucune donnée collectée ni partagée** : vidéos et réglages restent sur l'appareil, aucun SDK d'analyse, aucun envoi réseau |
| Autorisations sensibles | Aucune : `CAMERA` seulement, stockage limité à Android 9 |
| Politique de confidentialité | URL publique obligatoire (§7) |

3. **Fiche Play Store** (Store presence > Fiche principale) :

| Élément | Exigence | Suggestion |
|---|---|---|
| Icône | PNG 512×512, 32 bits | icône actuelle (`Resources\AppIcon`) exportée en 512 px |
| Bannière | PNG 1024×500 | visuel caméra + nom de l'application |
| Captures téléphone | 2 à 8, min. 320 px | 3 à 5 captures de l'interface (aperçu, délai, ralenti) |
| Description courte | ≤ 80 caractères | « Caméra à retard : filmez, puis revoyez et enregistrez en ralenti. » |
| Description complète | ≤ 4000 caractères | délai vidéo, ralenti (30 → 240 fps), MP4 écrit dans `DCIM/Camera` |
| E-mail de contact | obligatoire | adresse suivie |
| Catégorie | obligatoire | Photographie (ou Lecteurs et éditeurs vidéo) |

Ne pas promettre les 120/240 fps « garantis » : la cadence dépend du matériel
(voir `docs/DEVELOPPEMENT.md` § Cadences d'enregistrement).

---

## 7. Héberger la politique de confidentialité

Play exige une **URL publique** accessible sans authentification. La page prête à
publier est [`privacy.html`](privacy.html) (HTML autonome, mise en page incluse).

> ⚠️ Le dépôt `adrienga-prog/delay-cam` est **privé** : GitHub Pages sur dépôt privé
> exige un plan payant (Pro/Team). Sinon, créer un petit dépôt **public** dédié.

### Option A — dépôt public dédié (gratuit, recommandé)

1. sur GitHub : *New repository* → nom `gallidelay-legal`, visibilité **Public**,
   sans README ;
2. copier `docs/privacy.html` en `index.html` dans ce dépôt, puis pousser :
   ```powershell
   # dans un dossier vide
   git init
   Copy-Item "<chemin>\Delay Cam\docs\privacy.html" index.html
   git add index.html; git commit -m "Politique de confidentialité GalliDelay Cam"
   git branch -M main; git remote add origin https://github.com/adrienga-prog/gallidelay-legal.git
   git push -u origin main
   ```
3. *Settings > Pages* → *Deploy from a branch* → branche `main`, dossier `/ (root)` ;
4. URL publique (quelques minutes après activation) :
   **`https://adrienga-prog.github.io/gallidelay-legal/`**

### Option B — ce dépôt devient public

*Settings > General > Danger zone > Change visibility* → Public, puis
*Settings > Pages* → branche `main`, dossier **`/docs`**.
URL : `https://adrienga-prog.github.io/delay-cam/privacy.html`

### Option C — garder le dépôt privé

GitHub Pages sur dépôt privé nécessite GitHub Pro/Team. Même réglage que l'option B
(branche `main`, dossier `/docs`).

Dans tous les cas, coller l'URL finale dans
*Configurer votre application > Politique de confidentialité*, puis vérifier qu'elle
s'ouvre bien dans une fenêtre de navigation privée (aucune authentification).

Coller cette URL dans *Configurer votre application > Politique de confidentialité*.

---

## 8. Tests internes puis test fermé

**Test interne** (immédiat, 100 testeurs, aucun délai) :

1. *Tests > Test interne > Créer une release* ;
2. importer le `.aab` produit au §5, ajouter les notes de version ;
3. déployer, copier le lien d'opt-in et l'installer sur le téléphone de test ;
4. vérifier sur l'appareil : caméra, délai, enregistrement, lecture du MP4,
   autorisation caméra, rotation.

**Test fermé** (obligatoire pour un compte personnel) :

1. *Tests > Test fermé > Créer une piste*, ajouter les adresses e-mail des testeurs
   (12 minimum) ;
2. les testeurs acceptent l'invitation et installent l'application (opt-in continu) ;
3. attendre **14 jours consécutifs** avec au moins 12 testeurs opt-in ;
4. *Tableau de bord > Demander l'accès à la production* et répondre au questionnaire
   (description de l'app, déroulé des tests, retours pris en compte).

Les 14 jours ne démarrent qu'une fois 12 testeurs réellement opt-in : lancer cette
étape dès que le test interne est concluant, sans attendre la fiche définitive.

---

## 9. Passer en production

1. *Production > Créer une release* : importer le même `.aab` (ou une version
   supérieure), notes de version, *Enregistrer* puis *Examiner la release* ;
2. corriger les éventuels avertissements de pré-examen (permissions, sécurité des
   données, classification) ;
3. *Déployer* : 100 % ou progressif (10 % → 50 % → 100 %) ;
4. premier examen Google : de quelques heures à 7 jours.

---

## 10. Publier une mise à jour

1. incrémenter la version dans `Directory.Build.props` (`AppVersionMinor` ou
   `AppVersionPatch`) ;
2. compléter `CHANGELOG.md` ;
3. commit + tag git `v<ApplicationDisplayVersion>` ;
4. reconstruire :
   `powershell -ExecutionPolicy Bypass -File scripts\Build-AndroidBundle.ps1` ;
5. *Production > Créer une release* > importer le nouveau `.aab` (même clé d'upload).

Le `versionCode` doit être **strictement supérieur** au dernier code publié ; il est
calculé automatiquement, donc une simple incrémentation de version suffit.

---

## 11. Pièges connus

- **Bundle signé avec la clé de débogage** : Play répond « signed with a debug
  certificate ». Vérifier que `Signing.props` existe et que `jarsigner -verify`
  affiche `CN=GalliDelay Cam`.
- **`versionCode` déjà utilisé** : incrémenter la version dans
  `Directory.Build.props`, jamais à la main dans le manifeste.
- **Package du bundle différent de celui de la fiche Play** : Play refuse l'upload
  (« *The package name of the uploaded bundle doesn't match* »). Le `ApplicationId`
  du projet doit correspondre au caractère près à `com.tlbstudio.gallidelaycam`.
- **Version publique en `alpha`** : pour une première diffusion large, préférer
  `0.8.0-beta.1` (le suffixe reste visible dans la fiche technique).
- **Écriture directe dans `DCIM/Camera`** : autorisée à partir d'Android 11. Sur
  Android 10 (API 29), le chemin direct peut échouer : si cette cible compte,
  migrer l'enregistrement vers `MediaStore` (`VideoEncoder.cs` /
  `HighSpeedSurfaceEncoder.cs`, méthode `Start`).
- **`android:allowBackup="true"`** : réglages et journaux sauvegardés par Android ;
  passer à `false` si la politique de confidentialité doit exclure toute sauvegarde.

---

## 12. Checklist avant chaque envoi

- [ ] `ApplicationId` définitif
- [ ] version incrémentée + `CHANGELOG.md` + tag git
- [ ] `Signing.props` présent, `.keystore` et mots de passe sauvegardés
- [ ] bundle construit, `versionCode` / `targetSdk` contrôlés
- [ ] testé sur appareil en **Release** (pas seulement en Debug)
- [ ] politique de confidentialité en ligne
- [ ] fiche Play complète (icône 512, bannière 1024×500, captures, descriptions)
- [ ] sécurité des données, classification du contenu, public cible à jour
- [ ] test interne concluant, puis test fermé 12 testeurs / 14 jours si compte personnel

---

## 13. Mettre à jour une application déjà publiée

Compte développeur : `6918012066542333268` (titulaire `adrienga@outlook.com`).

Accès direct : <https://play.google.com/console/u/0/developers/6918012066542333268/app-list>

### 13.1 Les trois règles à ne pas violer

| Règle | Ce qui se passe sinon |
|---|---|
| **Même nom de package** que la fiche existante (ne pas toucher à l'`ApplicationId`) | Play traite le fichier comme une autre application : nouvelle fiche, installations et avis perdus |
| **Même clé d'upload** que la première version | « Your APK or Android App Bundle is signed with the wrong key » |
| **`versionCode` strictement supérieur** au dernier envoyé | « Version code … has already been used » |

### 13.2 Retrouver les informations de la fiche existante

| Information | Où la lire |
|---|---|
| Nom de package | Play Console > l'application > *Tester et publier* > **Explorateur de bundles** (*App bundle explorer*) ; ou l'URL publique `https://play.google.com/store/apps/details?id=<package>` |
| Dernier `versionCode` | même écran : colonne *Version code* du dernier bundle envoyé |
| Empreinte de la clé d'upload | *Tester et publier* > **Intégrité de l'application** (*App integrity*) > *Certificat de clé d'upload* |

Le projet a utilisé `com.companyname.delaycam` jusqu'à la `0.8.0`, puis
`com.tlbstudio.gallidelaycam` à partir de la première publication (fiche Play créée
le 18/12/2026 ; l'ancien brouillon `com.delaycam` a été supprimé sans avoir été
publié). Toute mise à jour doit conserver `com.tlbstudio.gallidelaycam`.

### 13.3 La clé d'upload : trois cas

| Situation | Procédure |
|---|---|
| Le `.keystore`, l'alias et les mots de passe sont encore disponibles | ne rien regénérer ; créer `Signing.props` avec ces valeurs (§4) et construire le bundle |
| Clé perdue **et Play App Signing activé** | *Intégrité de l'application* > **Demander une réinitialisation de la clé d'upload** ; générer une nouvelle clé (`scripts\New-AndroidKeystore.ps1`), puis suivre les instructions de Google (1 à 2 jours ouvrés) |
| Clé perdue **et Play App Signing désactivé** | aucune mise à jour possible : il faut publier une nouvelle application (nouvel identifiant) |

Play App Signing est actif quand *Intégrité de l'application* > *Signature d'application*
affiche une clé détenue par Google.

> La clé de débogage (`CN=Android Debug`, dans
> `%LOCALAPPDATA%\Xamarin\Mono for Android\debug.keystore`) n'est **jamais** une clé
> d'upload valide : Play refuse un bundle signé avec elle.

### 13.4 Construire le bundle de mise à jour

1. incrémenter la version dans `Directory.Build.props` (`AppVersionPatch`, ou
   `AppVersionMinor` pour une évolution) ;
2. compléter `CHANGELOG.md`, commit + tag `v<version>` ;
3. construire :

```powershell
# versionCode calculé (0.9.0 -> 900)
powershell -ExecutionPolicy Bypass -File scripts\Build-AndroidBundle.ps1

# si le versionCode publié est supérieur au code calculé, le forcer :
powershell -ExecutionPolicy Bypass -File scripts\Build-AndroidBundle.ps1 -VersionCode 1500
```

4. contrôler la ligne `manifeste : versionCode=…` : elle doit être **supérieure** au
   dernier code publié (lu au §13.2). Le script échoue volontairement si le
   manifeste ne correspond pas — le SDK Android met le manifeste en cache et
   réutilise sinon l'ancienne version.


### 13.5 Envoyer la mise à jour (pas à pas)

1. Play Console > **Toutes les applications** > l'application concernée ;
2. *Tester et publier* > *Tests* > **Test interne** (*Internal testing*) : l'envoi
   est validé en quelques minutes, sans revue complète ;
3. **Créer une release** (*Create new release*) ;
4. *App bundles* > **Importer** > sélectionner le `.aab` de `artifacts\` ;
5. renseigner les **notes de version** (français) ;
6. **Suivant** > **Enregistrer** > **Examiner la release** : corriger tout
   avertissement rouge (versionCode, clé, API cible, sécurité des données) ;
7. **Déployer** (*Start rollout*) sur le canal interne ;
8. ouvrir le lien d'opt-in sur un appareil de test, installer, vérifier
   (caméra, délai, enregistrement, lecture MP4) ;
9. quand le test est concluant : *Production* > **Créer une release** > le bundle
   déjà envoyé est proposé (aucun nouveau fichier à envoyer) > notes de version >
   **Déployer** (10-20 %, puis 100 % une fois les statistiques saines).

La revue d'une mise à jour prend en général quelques heures (jusqu'à quelques jours
pour un changement d'autorisations ou de politique).

### 13.6 Erreurs Play fréquentes

| Message | Cause | Correctif |
|---|---|---|
| `Version code N has already been used` | `versionCode` déjà publié | incrémenter la version ou relancer avec `-VersionCode <N+1>` |
| `signed with the wrong key` / `Upload key certificate does not match` | clé différente de la première version | retrouver la bonne clé, sinon réinitialisation (§13.3) |
| `signed with a debug certificate` | `Signing.props` absent ou ignoré | §4, puis reconstruire |
| `Your app currently targets API level …` | cible trop ancienne | le projet cible 36, vérifier `targetSdk` affiché par le script |
| `App bundle was not signed` | build lancé sans `Signing.props` | idem « debug certificate » |

### 13.7 Vérifier que la bonne version est publiée

- Play Console > *App bundle explorer* : le `versionCode` affiché doit être celui du
  bundle construit ;
- sur l'appareil : la page « Infos » de l'application affiche la version installée
  (également écrite au démarrage dans le journal, catégorie `App`) ;
- Play Store > fiche > *À propos de cette application* > version.

### 13.8 Ce qui ne s'applique plus

Le test fermé de **12 testeurs pendant 14 jours** (§3, §8) concerne uniquement
l'ouverture d'un compte personnel **avant sa première mise en production**. Une
application déjà publiée n'a plus à le refaire : seuls les canaux internes/fermés
restent utiles pour valider une version avant de la diffuser.

---

## 14. Passage en production — état de la release 0.9.0

| Point | Valeur |
|---|---|
| `versionName` / `versionCode` | `0.9.0-beta.1` / **900** |
| Package | `com.tlbstudio.gallidelaycam` |
| Bundle | `artifacts\GalliDelayCam-0.9.0-beta.1-vc900.aab` |
| Signature | clé d'upload déclarée dans `Signing.props` (`META-INF/*.RSA` dans le bundle) |
| Politique de confidentialité | <https://adrienga-prog.github.io/delay-cam/> |
| Cible | `targetSdk 36`, `minSdk 24`, 64 bits |
| Réglages de build | `AndroidPackageFormat=aab`, `RunAOTCompilation=true`, `AndroidLinkMode=SdkOnly` (figés dans le `.csproj` pour toute configuration Release) |

### 14.1 Checklist avant « Déployer » en production

- [ ] `scripts\Build-AndroidBundle.ps1` affiche `manifeste : versionCode=900` ;
- [ ] le bundle est **signé** (erreur Play sinon : `signed with a debug certificate`) ;
- [ ] passage par le **test fermé** : installation, aperçu, délai, enregistrement,
      lecture du MP4 dans la galerie, nommage `DelayCam - 01 - …` ;
- [ ] fiche Play : icône **512×512**, au moins 2 captures 1080×1920, description courte
      et longue, graphisme de bannière ;
- [ ] *Sécurité des données* → « aucune donnée collectée » (cohérent avec la politique) ;
- [ ] *Classification du contenu* et *Public cible* renseignés ;
- [ ] URL de la politique de confidentialité accessible sans compte ;
- [ ] diffusion progressive (10-20 %, puis 100 % après 24-48 h sans anomalie).

### 14.2 Après le déploiement

- Surveiller *Android vitals* (crashs/ANR) et les avis Play ;
- un rapport terrain se récupère depuis l'application : appui sur la ligne de statut →
  *Diagnostic* → *Partager le fichier de log* (les traces `Debug` sont désactivées en
  Release, mais les événements caméra/encodage et les erreurs restent écrites) ;
- conserver l'`.aab` et le tag git `v0.9.0-beta.1` : seule copie exacte de ce qui a été
  publié.

### 14.3 APK de test (hors Play)

Play n'accepte que l'`.aab`, mais un **APK signé** reste pratique pour installer
l'application à la main sur un appareil :

```powershell
# APK Release signé (même clé d'upload que le bundle)
dotnet build "Delay Cam.csproj" -t:Build -f net10.0-android -c Release -p:AndroidPackageFormat=apk

# résultat : bin\Release\net10.0-android\com.tlbstudio.gallidelaycam-Signed.apk
adb install -r "bin\Release\net10.0-android\com.tlbstudio.gallidelaycam-Signed.apk"
```

Vérification de la signature (JDK du SDK Android) :

```powershell
$env:JAVA_HOME = 'C:\Program Files\Android\openjdk\jdk-21.0.13.1'
& "C:\Program Files (x86)\Android\android-sdk\build-tools\37.0.0\apksigner.bat" `
    verify --print-certs "bin\Release\net10.0-android\com.tlbstudio.gallidelaycam-Signed.apk"
```

Attendu : `CN=GalliDelay Cam, OU=Android, O=Galli, C=FR` et le même `versionCode` que
l'`.aab`. L'APK ne doit **jamais** être déposé sur Play.

### 14.4 Avertissements Play à l'import du bundle

Deux avertissements (non bloquants) apparaissent à chaque envoi :

| Avertissement | Cause | Action |
|---|---|---|
| « Aucun fichier de désobscurcissement n'est associé à cet App Bundle » | Play ne reçoit aucun `mapping.txt` | **Sans objet** : le code managé .NET n'est pas obfusqué, et R8 tourne avec `-dontobfuscate` pour la couche Java générée (les noms doivent rester stables pour la liaison JNI). Il n'existe donc pas de mapping à fournir ; l'avertissement est informatif. |
| « Cet App Bundle contient du code natif, et vous n'avez pas importé de symboles de débogage » | Le bundle embarque `libmonodroid.so`, `libmonosgen-2.0.so` et 89 `libaot-*.dll.so` par ABI | Importer **`artifacts\<nom>-native-symbols.zip`** dans le champ *Symboles de débogage natif* de la page de release. |

Le zip de symboles est produit **automatiquement** par
`scripts\Build-AndroidBundle.ps1` (16 Mo environ, 184 fichiers) :

```
arm64-v8a\libaot-Delay Cam.dll.so        ← obj\…\android-arm64\aot\*.dll.so (non strippés)
arm64-v8a\libaot-System.Private.CoreLib.dll.so
arm64-v8a\libassembly-store.so
arm64-v8a\libxamarin-app.so
arm64-v8a\libxamarin-app.dbg.so
x86_64\…                                 ← idem pour l'autre ABI
```

Les bibliothèques du runtime (`libmonodroid.so`, `libmonosgen-2.0.so`,
`libSystem.*.Native.so`) proviennent des packs .NET déjà strippés : elles ne sont pas
dans le zip, et Play accepte un envoi partiel.




