# Publier GalliDelay Cam sur Google Play

Marche Ã  suivre de bout en bout pour dÃ©poser l'application sur un compte Google
Play : prÃ©paration du projet, clÃ© de signature, construction du bundle, crÃ©ation
de la fiche, tests obligatoires et mise en production.

> [!IMPORTANT]
> Deux dÃ©cisions sont **irrÃ©versibles** une fois la premiÃ¨re version publiÃ©e :
> l'`ApplicationId` (Â§2) et la clÃ© d'upload (Â§4). Les traiter avant tout envoi.
>
> **Application dÃ©jÃ  publiÃ©e sur le compte ?** Ne pas changer l'identifiant : voir
> la procÃ©dure de mise Ã  jour en **Â§13**.

---

## 1. Ã‰tat des lieux du projet

| Point | Ã‰tat |
|---|---|
| Format envoyÃ© Ã  Play | **AAB** (Android App Bundle) produit par `scripts\Build-AndroidBundle.ps1` |
| Cible API | `targetSdk 36` â€” conforme Ã  l'exigence Play depuis le 31/08/2026 |
| API minimale | `minSdk 24` (Android 7.0) â€” minimum exigÃ© par Play pour toute nouvelle application ; architecture 64 bits incluse |
| `versionName` | lue dans `Directory.Build.props` (source de vÃ©ritÃ©) |
| `versionCode` | calculÃ© : `Majeure*10000 + Mineure*100 + Patch` â†’ `0.9.0` = **900** ; forÃ§able avec `-VersionCode` (Â§13.4) |
| Signature | `Signing.props` + magasin de clÃ©s (Ã  crÃ©er, Â§4) â€” une app dÃ©jÃ  publiÃ©e exige **sa** clÃ© (Â§13.3) |
| Identifiant | `com.tlbstudio.gallidelaycam` â€” **dÃ©finitif** (fixÃ© Ã  la crÃ©ation de la fiche Play) |
| Politique de confidentialitÃ© | publiÃ©e par GitHub Pages : <https://adrienga-prog.github.io/delay-cam/> (`docs/privacy.html`, Â§7) |

Permissions rÃ©ellement demandÃ©es :

- `CAMERA` (permission normale, aucune justification particuliÃ¨re exigÃ©e) ;
- `WRITE_EXTERNAL_STORAGE` **limitÃ©e Ã  `maxSdkVersion=28`** : au-delÃ , l'application
  crÃ©e ses propres fichiers dans `DCIM/Camera` sans permission. Aucune permission
  de stockage Â« sensible Â» (`MANAGE_EXTERNAL_STORAGE`, `READ_MEDIA_*`) ;
- `INTERNET` / `ACCESS_NETWORK_STATE` : hÃ©ritÃ©es du modÃ¨le MAUI, utilisÃ©es par le
  dÃ©bogueur et le Hot Reload. L'application n'effectue **aucune** connexion sortante.

---

## 2. Choisir l'identifiant dÃ©finitif (avant tout envoi)

> [!WARNING]
> **Application dÃ©jÃ  publiÃ©e ?** Ne rien changer ici : l'`ApplicationId` doit rester
> exactement celui de la fiche Play existante. Passer directement au **Â§13**.

L'`ApplicationId` est l'identitÃ© permanente de l'application sur Play et sur
l'appareil. **Il ne peut plus Ãªtre modifiÃ© aprÃ¨s la premiÃ¨re publication** : le
changer ensuite crÃ©e une application diffÃ©rente (nouvelle fiche, installations
perdues).

```xml
<!-- Delay Cam.csproj -->
<ApplicationId>com.galli.gallidelaycam</ApplicationId>
```

RÃ¨gles et conseils :

- format inversÃ© `com.<Ã©diteur>.<produit>`, uniquement lettres, chiffres et `.` ;
- Ã©viter `com.companyname.*` et `com.example.*`, ainsi que tout segment pouvant
  Ãªtre confondu avec une marque existante ;
- ne pas rÃ©utiliser un identifiant dÃ©jÃ  publiÃ© par quelqu'un d'autre ;
- aprÃ¨s modification, l'application installÃ©e sur le tÃ©lÃ©phone devient une
  **autre** application : la dÃ©sinstaller manuellement (les rÃ©glages internes sont
  perdus, les vidÃ©os de `DCIM/Camera` restent).

Penser Ã  l'inscrire dans le `CHANGELOG.md` (changement visible : nouvel identifiant).

---

## 3. Compte dÃ©veloppeur Google Play

1. CrÃ©er le compte sur <https://play.google.com/console> (frais d'inscription
   uniques de 25 USD, valables Ã  vie).
2. Renseigner l'identitÃ© : nom, adresse, tÃ©lÃ©phone, piÃ¨ce d'identitÃ© et
   justificatif d'adresse. Compte **personnel** ou **organisation** (une
   organisation exige un numÃ©ro D-U-N-S).
3. **Validation d'appareil** (comptes personnels rÃ©cents) : Play Console >
   Accueil > Â« Confirmer que vous avez accÃ¨s Ã  un appareil mobile Android Â», puis
   scanner le QR code avec l'application *Play Console* sur un tÃ©lÃ©phone physique
   Android 10+ non rootÃ©.
4. **Test obligatoire** : un compte **personnel** crÃ©Ã© aprÃ¨s le 13/11/2023 ne peut
   pas publier en production sans un **test fermÃ© d'au moins 12 testeurs opt-in en
   continu pendant 14 jours**. Les comptes Â« organisation Â» en sont dispensÃ©s.
   Lancer ce test tÃ´t (Â§8) : c'est le dÃ©lai le plus long du parcours.

---

## 4. CrÃ©er la clÃ© d'upload (une seule fois)

```powershell
powershell -ExecutionPolicy Bypass -File scripts\New-AndroidKeystore.ps1
```

Le script :

- dÃ©tecte `keytool.exe` (JDK 21 du SDK Android, `JAVA_HOME`, JDK installÃ©s) ;
- crÃ©e `secrets\upload.keystore` (PKCS12, RSA 4096, validitÃ© 30 ans) ;
- demande les deux mots de passe (saisie masquÃ©e) ;
- Ã©crit `Signing.props` Ã  la racine, importÃ© automatiquement par
  `Delay Cam.csproj` pour les builds **Release Android** uniquement ;
- vÃ©rifie que la clÃ© est lisible et affiche son empreinte SHA-256.

Ã‰quivalent manuel :

```powershell
& 'C:\Program Files\Android\openjdk\jdk-21.0.13.1\bin\keytool.exe' -genkeypair -v `
  -storetype PKCS12 -keystore secrets\upload.keystore -alias gallidelay-upload `
  -keyalg RSA -keysize 4096 -validity 10950 `
  -dname "CN=GalliDelay Cam, OU=Android, O=Galli, C=FR"
```

Puis recopier les valeurs dans `Signing.props` (modÃ¨le : `Signing.props.example`).

> [!CAUTION]
> - `Signing.props`, `secrets\` et `artifacts\` sont **ignorÃ©s par Git** : ne jamais
>   committer la clÃ© ni les mots de passe, ne jamais les laisser dans un dossier
>   partagÃ© ou synchronisÃ© publiquement.
> - **Sauvegarder** le `.keystore`, l'alias et les mots de passe hors du PC
>   (gestionnaire de mots de passe + copie hors ligne). Perdus, plus aucune mise Ã 
>   jour n'est possible sans rÃ©initialisation de la clÃ© d'upload (1 Ã  2 jours
>   ouvrÃ©s, et seulement avec Play App Signing activÃ©).
> - Ne **jamais** relancer le script avec `-Force` aprÃ¨s la premiÃ¨re publication :
>   toutes les versions suivantes doivent Ãªtre signÃ©es avec la mÃªme clÃ©.
> - La Play Console active automatiquement **Play App Signing** : Google conserve la
>   clÃ© de signature finale, la clÃ© locale n'est que la Â« clÃ© d'upload Â».

---

## 5. Construire le bundle

```powershell
powershell -ExecutionPolicy Bypass -File scripts\Build-AndroidBundle.ps1
```

Le script vÃ©rifie `Signing.props` et la prÃ©sence du magasin de clÃ©s, publie en
Release, puis affiche :

```
Version : 0.8.0-beta.1 (versionCode 800)
Bundle prÃªt :
  ...\artifacts\GDCam-0.8.0-beta.1-vc800.aab
  29,0 Mo
  manifeste : versionCode=800, versionName=0.8.0-beta.1, minSdk=21, targetSdk=36
```

Commande Ã©quivalente (sans copie dans `artifacts\`) :

```powershell
dotnet publish "Delay Cam.csproj" -f net10.0-android -c Release -p:AndroidPackageFormat=aab
```

ContrÃ´le de signature avant l'envoi :

```powershell
& 'C:\Program Files\Android\openjdk\jdk-21.0.13.1\bin\jarsigner.exe' -verify -certs `
  artifacts\GDCam-0.8.0-beta.1-vc800.aab
```

Un certificat auto-signÃ© (`self-signed`) est normal. Play refuse en revanche un
bundle signÃ© avec la **clÃ© de dÃ©bogage** (`CN=Android Debug`).
---

## 6. CrÃ©er l'application dans la Play Console

1. **Toutes les applications > CrÃ©er une application** :
   - nom : `GalliDelay Cam` ;
   - langue par dÃ©faut : FranÃ§ais ;
   - type : Application ; gratuit.
2. Remplir **Tableau de bord > Configurer votre application** :

| Ã‰cran | RÃ©ponse adaptÃ©e Ã  cette application |
|---|---|
| AccÃ¨s Ã  l'application | Toutes les fonctionnalitÃ©s sont accessibles sans compte ni restriction |
| Annonces | L'application ne contient pas d'annonces |
| Classification du contenu | Questionnaire IARC : application utilitaire photo/vidÃ©o, aucun contenu sensible |
| Public cible | 18 ans et plus (aucune fonction destinÃ©e aux enfants) |
| SÃ©curitÃ© des donnÃ©es | **Aucune donnÃ©e collectÃ©e ni partagÃ©e** : vidÃ©os et rÃ©glages restent sur l'appareil, aucun SDK d'analyse, aucun envoi rÃ©seau |
| Autorisations sensibles | Aucune : `CAMERA` seulement, stockage limitÃ© Ã  Android 9 |
| Politique de confidentialitÃ© | URL publique obligatoire (Â§7) |

3. **Fiche Play Store** (Store presence > Fiche principale) :

| Ã‰lÃ©ment | Exigence | Suggestion |
|---|---|---|
| IcÃ´ne | PNG 512Ã—512, 32 bits | icÃ´ne actuelle (`Resources\AppIcon`) exportÃ©e en 512 px |
| BanniÃ¨re | PNG 1024Ã—500 | visuel camÃ©ra + nom de l'application |
| Captures tÃ©lÃ©phone | 2 Ã  8, min. 320 px | 3 Ã  5 captures de l'interface (aperÃ§u, dÃ©lai, ralenti) |
| Description courte | â‰¤ 80 caractÃ¨res | Â« CamÃ©ra Ã  retard : filmez, puis revoyez et enregistrez en ralenti. Â» |
| Description complÃ¨te | â‰¤ 4000 caractÃ¨res | dÃ©lai vidÃ©o, ralenti (30 â†’ 240 fps), MP4 Ã©crit dans `DCIM/Camera` |
| E-mail de contact | obligatoire | adresse suivie |
| CatÃ©gorie | obligatoire | Photographie (ou Lecteurs et Ã©diteurs vidÃ©o) |

Ne pas promettre les 120/240 fps Â« garantis Â» : la cadence dÃ©pend du matÃ©riel
(voir `docs/DEVELOPPEMENT.md` Â§ Cadences d'enregistrement).

---

## 7. HÃ©berger la politique de confidentialitÃ©

Play exige une **URL publique** accessible sans authentification. La page prÃªte Ã 
publier est [`privacy.html`](privacy.html) (HTML autonome, mise en page incluse).

> âš ï¸ Le dÃ©pÃ´t `adrienga-prog/delay-cam` est **privÃ©** : GitHub Pages sur dÃ©pÃ´t privÃ©
> exige un plan payant (Pro/Team). Sinon, crÃ©er un petit dÃ©pÃ´t **public** dÃ©diÃ©.

### Option A â€” dÃ©pÃ´t public dÃ©diÃ© (gratuit, recommandÃ©)

1. sur GitHub : *New repository* â†’ nom `gallidelay-legal`, visibilitÃ© **Public**,
   sans README ;
2. copier `docs/privacy.html` en `index.html` dans ce dÃ©pÃ´t, puis pousser :
   ```powershell
   # dans un dossier vide
   git init
   Copy-Item "<chemin>\Delay Cam\docs\privacy.html" index.html
   git add index.html; git commit -m "Politique de confidentialitÃ© GalliDelay Cam"
   git branch -M main; git remote add origin https://github.com/adrienga-prog/gallidelay-legal.git
   git push -u origin main
   ```
3. *Settings > Pages* â†’ *Deploy from a branch* â†’ branche `main`, dossier `/ (root)` ;
4. URL publique (quelques minutes aprÃ¨s activation) :
   **`https://adrienga-prog.github.io/gallidelay-legal/`**

### Option B â€” ce dÃ©pÃ´t devient public

*Settings > General > Danger zone > Change visibility* â†’ Public, puis
*Settings > Pages* â†’ branche `main`, dossier **`/docs`**.
URL : `https://adrienga-prog.github.io/delay-cam/privacy.html`

### Option C â€” garder le dÃ©pÃ´t privÃ©

GitHub Pages sur dÃ©pÃ´t privÃ© nÃ©cessite GitHub Pro/Team. MÃªme rÃ©glage que l'option B
(branche `main`, dossier `/docs`).

Dans tous les cas, coller l'URL finale dans
*Configurer votre application > Politique de confidentialitÃ©*, puis vÃ©rifier qu'elle
s'ouvre bien dans une fenÃªtre de navigation privÃ©e (aucune authentification).

Coller cette URL dans *Configurer votre application > Politique de confidentialitÃ©*.

---

## 8. Tests internes puis test fermÃ©

**Test interne** (immÃ©diat, 100 testeurs, aucun dÃ©lai) :

1. *Tests > Test interne > CrÃ©er une release* ;
2. importer le `.aab` produit au Â§5, ajouter les notes de version ;
3. dÃ©ployer, copier le lien d'opt-in et l'installer sur le tÃ©lÃ©phone de test ;
4. vÃ©rifier sur l'appareil : camÃ©ra, dÃ©lai, enregistrement, lecture du MP4,
   autorisation camÃ©ra, rotation.

**Test fermÃ©** (obligatoire pour un compte personnel) :

1. *Tests > Test fermÃ© > CrÃ©er une piste*, ajouter les adresses e-mail des testeurs
   (12 minimum) ;
2. les testeurs acceptent l'invitation et installent l'application (opt-in continu) ;
3. attendre **14 jours consÃ©cutifs** avec au moins 12 testeurs opt-in ;
4. *Tableau de bord > Demander l'accÃ¨s Ã  la production* et rÃ©pondre au questionnaire
   (description de l'app, dÃ©roulÃ© des tests, retours pris en compte).

Les 14 jours ne dÃ©marrent qu'une fois 12 testeurs rÃ©ellement opt-in : lancer cette
Ã©tape dÃ¨s que le test interne est concluant, sans attendre la fiche dÃ©finitive.

---

## 9. Passer en production

1. *Production > CrÃ©er une release* : importer le mÃªme `.aab` (ou une version
   supÃ©rieure), notes de version, *Enregistrer* puis *Examiner la release* ;
2. corriger les Ã©ventuels avertissements de prÃ©-examen (permissions, sÃ©curitÃ© des
   donnÃ©es, classification) ;
3. *DÃ©ployer* : 100 % ou progressif (10 % â†’ 50 % â†’ 100 %) ;
4. premier examen Google : de quelques heures Ã  7 jours.

---

## 10. Publier une mise Ã  jour

1. incrÃ©menter la version dans `Directory.Build.props` (`AppVersionMinor` ou
   `AppVersionPatch`) ;
2. complÃ©ter `CHANGELOG.md` ;
3. commit + tag git `v<ApplicationDisplayVersion>` ;
4. reconstruire :
   `powershell -ExecutionPolicy Bypass -File scripts\Build-AndroidBundle.ps1` ;
5. *Production > CrÃ©er une release* > importer le nouveau `.aab` (mÃªme clÃ© d'upload).

Le `versionCode` doit Ãªtre **strictement supÃ©rieur** au dernier code publiÃ© ; il est
calculÃ© automatiquement, donc une simple incrÃ©mentation de version suffit.

---

## 11. PiÃ¨ges connus

- **Bundle signÃ© avec la clÃ© de dÃ©bogage** : Play rÃ©pond Â« signed with a debug
  certificate Â». VÃ©rifier que `Signing.props` existe et que `jarsigner -verify`
  affiche `CN=GalliDelay Cam`.
- **`versionCode` dÃ©jÃ  utilisÃ©** : incrÃ©menter la version dans
  `Directory.Build.props`, jamais Ã  la main dans le manifeste.
- **Package du bundle diffÃ©rent de celui de la fiche Play** : Play refuse l'upload
  (Â« *The package name of the uploaded bundle doesn't match* Â»). Le `ApplicationId`
  du projet doit correspondre au caractÃ¨re prÃ¨s Ã  `com.tlbstudio.gallidelaycam`.
- **Version publique en `alpha`** : pour une premiÃ¨re diffusion large, prÃ©fÃ©rer
  `0.8.0-beta.1` (le suffixe reste visible dans la fiche technique).
- **Ã‰criture directe dans `DCIM/Camera`** : autorisÃ©e Ã  partir d'Android 11. Sur
  Android 10 (API 29), le chemin direct peut Ã©chouer : si cette cible compte,
  migrer l'enregistrement vers `MediaStore` (`VideoEncoder.cs` /
  `HighSpeedSurfaceEncoder.cs`, mÃ©thode `Start`).
- **`android:allowBackup="true"`** : rÃ©glages et journaux sauvegardÃ©s par Android ;
  passer Ã  `false` si la politique de confidentialitÃ© doit exclure toute sauvegarde.

---

## 12. Checklist avant chaque envoi

- [ ] `ApplicationId` dÃ©finitif
- [ ] version incrÃ©mentÃ©e + `CHANGELOG.md` + tag git
- [ ] `Signing.props` prÃ©sent, `.keystore` et mots de passe sauvegardÃ©s
- [ ] bundle construit, `versionCode` / `targetSdk` contrÃ´lÃ©s
- [ ] testÃ© sur appareil en **Release** (pas seulement en Debug)
- [ ] politique de confidentialitÃ© en ligne
- [ ] fiche Play complÃ¨te (icÃ´ne 512, banniÃ¨re 1024Ã—500, captures, descriptions)
- [ ] sÃ©curitÃ© des donnÃ©es, classification du contenu, public cible Ã  jour
- [ ] test interne concluant, puis test fermÃ© 12 testeurs / 14 jours si compte personnel

---

## 13. Mettre Ã  jour une application dÃ©jÃ  publiÃ©e

Compte dÃ©veloppeur : `6918012066542333268` (titulaire `adrienga@outlook.com`).

AccÃ¨s direct : <https://play.google.com/console/u/0/developers/6918012066542333268/app-list>

### 13.1 Les trois rÃ¨gles Ã  ne pas violer

| RÃ¨gle | Ce qui se passe sinon |
|---|---|
| **MÃªme nom de package** que la fiche existante (ne pas toucher Ã  l'`ApplicationId`) | Play traite le fichier comme une autre application : nouvelle fiche, installations et avis perdus |
| **MÃªme clÃ© d'upload** que la premiÃ¨re version | Â« Your APK or Android App Bundle is signed with the wrong key Â» |
| **`versionCode` strictement supÃ©rieur** au dernier envoyÃ© | Â« Version code â€¦ has already been used Â» |

### 13.2 Retrouver les informations de la fiche existante

| Information | OÃ¹ la lire |
|---|---|
| Nom de package | Play Console > l'application > *Tester et publier* > **Explorateur de bundles** (*App bundle explorer*) ; ou l'URL publique `https://play.google.com/store/apps/details?id=<package>` |
| Dernier `versionCode` | mÃªme Ã©cran : colonne *Version code* du dernier bundle envoyÃ© |
| Empreinte de la clÃ© d'upload | *Tester et publier* > **IntÃ©gritÃ© de l'application** (*App integrity*) > *Certificat de clÃ© d'upload* |

Le projet a utilisÃ© `com.companyname.delaycam` jusqu'Ã  la `0.8.0`, puis
`com.tlbstudio.gallidelaycam` Ã  partir de la premiÃ¨re publication (fiche Play crÃ©Ã©e
le 18/12/2026 ; l'ancien brouillon `com.delaycam` a Ã©tÃ© supprimÃ© sans avoir Ã©tÃ©
publiÃ©). Toute mise Ã  jour doit conserver `com.tlbstudio.gallidelaycam`.

### 13.3 La clÃ© d'upload : trois cas

| Situation | ProcÃ©dure |
|---|---|
| Le `.keystore`, l'alias et les mots de passe sont encore disponibles | ne rien regÃ©nÃ©rer ; crÃ©er `Signing.props` avec ces valeurs (Â§4) et construire le bundle |
| ClÃ© perdue **et Play App Signing activÃ©** | *IntÃ©gritÃ© de l'application* > **Demander une rÃ©initialisation de la clÃ© d'upload** ; gÃ©nÃ©rer une nouvelle clÃ© (`scripts\New-AndroidKeystore.ps1`), puis suivre les instructions de Google (1 Ã  2 jours ouvrÃ©s) |
| ClÃ© perdue **et Play App Signing dÃ©sactivÃ©** | aucune mise Ã  jour possible : il faut publier une nouvelle application (nouvel identifiant) |

Play App Signing est actif quand *IntÃ©gritÃ© de l'application* > *Signature d'application*
affiche une clÃ© dÃ©tenue par Google.

> La clÃ© de dÃ©bogage (`CN=Android Debug`, dans
> `%LOCALAPPDATA%\Xamarin\Mono for Android\debug.keystore`) n'est **jamais** une clÃ©
> d'upload valide : Play refuse un bundle signÃ© avec elle.

### 13.4 Construire le bundle de mise Ã  jour

1. incrÃ©menter la version dans `Directory.Build.props` (`AppVersionPatch`, ou
   `AppVersionMinor` pour une Ã©volution) ;
2. complÃ©ter `CHANGELOG.md`, commit + tag `v<version>` ;
3. construire :

```powershell
# versionCode calculÃ© (0.9.0 -> 900)
powershell -ExecutionPolicy Bypass -File scripts\Build-AndroidBundle.ps1

# si le versionCode publiÃ© est supÃ©rieur au code calculÃ©, le forcer :
powershell -ExecutionPolicy Bypass -File scripts\Build-AndroidBundle.ps1 -VersionCode 1500
```

4. contrÃ´ler la ligne `manifeste : versionCode=â€¦` : elle doit Ãªtre **supÃ©rieure** au
   dernier code publiÃ© (lu au Â§13.2). Le script Ã©choue volontairement si le
   manifeste ne correspond pas â€” le SDK Android met le manifeste en cache et
   rÃ©utilise sinon l'ancienne version.


### 13.5 Envoyer la mise Ã  jour (pas Ã  pas)

1. Play Console > **Toutes les applications** > l'application concernÃ©e ;
2. *Tester et publier* > *Tests* > **Test interne** (*Internal testing*) : l'envoi
   est validÃ© en quelques minutes, sans revue complÃ¨te ;
3. **CrÃ©er une release** (*Create new release*) ;
4. *App bundles* > **Importer** > sÃ©lectionner le `.aab` de `artifacts\` ;
5. renseigner les **notes de version** (franÃ§ais) ;
6. **Suivant** > **Enregistrer** > **Examiner la release** : corriger tout
   avertissement rouge (versionCode, clÃ©, API cible, sÃ©curitÃ© des donnÃ©es) ;
7. **DÃ©ployer** (*Start rollout*) sur le canal interne ;
8. ouvrir le lien d'opt-in sur un appareil de test, installer, vÃ©rifier
   (camÃ©ra, dÃ©lai, enregistrement, lecture MP4) ;
9. quand le test est concluant : *Production* > **CrÃ©er une release** > le bundle
   dÃ©jÃ  envoyÃ© est proposÃ© (aucun nouveau fichier Ã  envoyer) > notes de version >
   **DÃ©ployer** (10-20 %, puis 100 % une fois les statistiques saines).

La revue d'une mise Ã  jour prend en gÃ©nÃ©ral quelques heures (jusqu'Ã  quelques jours
pour un changement d'autorisations ou de politique).

### 13.6 Erreurs Play frÃ©quentes

| Message | Cause | Correctif |
|---|---|---|
| `Version code N has already been used` | `versionCode` dÃ©jÃ  publiÃ© | incrÃ©menter la version ou relancer avec `-VersionCode <N+1>` |
| `signed with the wrong key` / `Upload key certificate does not match` | clÃ© diffÃ©rente de la premiÃ¨re version | retrouver la bonne clÃ©, sinon rÃ©initialisation (Â§13.3) |
| `signed with a debug certificate` | `Signing.props` absent ou ignorÃ© | Â§4, puis reconstruire |
| `Your app currently targets API level â€¦` | cible trop ancienne | le projet cible 36, vÃ©rifier `targetSdk` affichÃ© par le script |
| `App bundle was not signed` | build lancÃ© sans `Signing.props` | idem Â« debug certificate Â» |

### 13.7 VÃ©rifier que la bonne version est publiÃ©e

- Play Console > *App bundle explorer* : le `versionCode` affichÃ© doit Ãªtre celui du
  bundle construit ;
- sur l'appareil : la page Â« Infos Â» de l'application affiche la version installÃ©e
  (Ã©galement Ã©crite au dÃ©marrage dans le journal, catÃ©gorie `App`) ;
- Play Store > fiche > *Ã€ propos de cette application* > version.

### 13.8 Ce qui ne s'applique plus

Le test fermÃ© de **12 testeurs pendant 14 jours** (Â§3, Â§8) concerne uniquement
l'ouverture d'un compte personnel **avant sa premiÃ¨re mise en production**. Une
application dÃ©jÃ  publiÃ©e n'a plus Ã  le refaire : seuls les canaux internes/fermÃ©s
restent utiles pour valider une version avant de la diffuser.

---

## 14. Passage en production â€” Ã©tat de la release 0.9.0

| Point | Valeur |
|---|---|
| `versionName` / `versionCode` | `0.9.0-beta.1` / **900** |
| Package | `com.tlbstudio.gallidelaycam` |
| Bundle | `artifacts\GDCam-0.9.0-beta.1-vc900.aab` |
| Signature | clÃ© d'upload dÃ©clarÃ©e dans `Signing.props` (`META-INF/*.RSA` dans le bundle) |
| Politique de confidentialitÃ© | <https://adrienga-prog.github.io/delay-cam/> |
| Cible | `targetSdk 36`, `minSdk 24`, 64 bits |
| RÃ©glages de build | `AndroidPackageFormat=aab`, `RunAOTCompilation=true`, `AndroidLinkMode=SdkOnly` (figÃ©s dans le `.csproj` pour toute configuration Release) |

### 14.1 Checklist avant Â« DÃ©ployer Â» en production

- [ ] `scripts\Build-AndroidBundle.ps1` affiche `manifeste : versionCode=900` ;
- [ ] le bundle est **signÃ©** (erreur Play sinon : `signed with a debug certificate`) ;
- [ ] passage par le **test fermÃ©** : installation, aperÃ§u, dÃ©lai, enregistrement,
      lecture du MP4 dans la galerie, nommage `DelayCam - 01 - â€¦` ;
- [ ] fiche Play : icÃ´ne **512Ã—512**, au moins 2 captures 1080Ã—1920, description courte
      et longue, graphisme de banniÃ¨re ;
- [ ] *SÃ©curitÃ© des donnÃ©es* â†’ Â« aucune donnÃ©e collectÃ©e Â» (cohÃ©rent avec la politique) ;
- [ ] *Classification du contenu* et *Public cible* renseignÃ©s ;
- [ ] URL de la politique de confidentialitÃ© accessible sans compte ;
- [ ] diffusion progressive (10-20 %, puis 100 % aprÃ¨s 24-48 h sans anomalie).

### 14.2 AprÃ¨s le dÃ©ploiement

- Surveiller *Android vitals* (crashs/ANR) et les avis Play ;
- un rapport terrain se rÃ©cupÃ¨re depuis l'application : appui sur la ligne de statut â†’
  *Diagnostic* â†’ *Partager le fichier de log* (les traces `Debug` sont dÃ©sactivÃ©es en
  Release, mais les Ã©vÃ©nements camÃ©ra/encodage et les erreurs restent Ã©crites) ;
- conserver l'`.aab` et le tag git `v0.9.0-beta.1` : seule copie exacte de ce qui a Ã©tÃ©
  publiÃ©.

### 14.3 APK de test (hors Play)

Play n'accepte que l'`.aab`, mais un **APK signÃ©** reste pratique pour installer
l'application Ã  la main sur un appareil :

```powershell
# APK Release signÃ© (mÃªme clÃ© d'upload que le bundle)
dotnet build "Delay Cam.csproj" -t:Build -f net10.0-android -c Release -p:AndroidPackageFormat=apk

# rÃ©sultat : bin\Release\net10.0-android\com.tlbstudio.gallidelaycam-Signed.apk
adb install -r "bin\Release\net10.0-android\com.tlbstudio.gallidelaycam-Signed.apk"
```

VÃ©rification de la signature (JDK du SDK Android) :

```powershell
$env:JAVA_HOME = 'C:\Program Files\Android\openjdk\jdk-21.0.13.1'
& "C:\Program Files (x86)\Android\android-sdk\build-tools\37.0.0\apksigner.bat" `
    verify --print-certs "bin\Release\net10.0-android\com.tlbstudio.gallidelaycam-Signed.apk"
```

Attendu : `CN=GalliDelay Cam, OU=Android, O=Galli, C=FR` et le mÃªme `versionCode` que
l'`.aab`. L'APK ne doit **jamais** Ãªtre dÃ©posÃ© sur Play.

### 14.4 Avertissements Play Ã  l'import du bundle

Deux avertissements (non bloquants) apparaissent Ã  chaque envoi :

| Avertissement | Cause | Action |
|---|---|---|
| Â« Aucun fichier de dÃ©sobscurcissement n'est associÃ© Ã  cet App Bundle Â» | Play ne reÃ§oit aucun `mapping.txt` | **Sans objet** : le code managÃ© .NET n'est pas obfusquÃ©, et R8 tourne avec `-dontobfuscate` pour la couche Java gÃ©nÃ©rÃ©e (les noms doivent rester stables pour la liaison JNI). Il n'existe donc pas de mapping Ã  fournir ; l'avertissement est informatif. |
| Â« Cet App Bundle contient du code natif, et vous n'avez pas importÃ© de symboles de dÃ©bogage Â» | Le bundle embarque `libmonodroid.so`, `libmonosgen-2.0.so` et 89 `libaot-*.dll.so` par ABI | Importer **`artifacts\<nom>-native-symbols.zip`** dans le champ *Symboles de dÃ©bogage natif* de la page de release. |

Le zip de symboles est produit **automatiquement** par
`scripts\Build-AndroidBundle.ps1` (16 Mo environ, 184 fichiers) :

```
arm64-v8a\libaot-Delay Cam.dll.so        â† obj\â€¦\android-arm64\aot\*.dll.so (non strippÃ©s)
arm64-v8a\libaot-System.Private.CoreLib.dll.so
arm64-v8a\libassembly-store.so
arm64-v8a\libxamarin-app.so
arm64-v8a\libxamarin-app.dbg.so
x86_64\â€¦                                 â† idem pour l'autre ABI
```

Les bibliothÃ¨ques du runtime (`libmonodroid.so`, `libmonosgen-2.0.so`,
`libSystem.*.Native.so`) proviennent des packs .NET dÃ©jÃ  strippÃ©s : elles ne sont pas
dans le zip, et Play accepte un envoi partiel.




