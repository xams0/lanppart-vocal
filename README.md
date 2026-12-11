# Lanppart Vocal

Vocal LAN ultra basse latence pour les événements Lanppart 3, façon Discord, 100 % hors ligne et sans serveur.

- **Pair-à-pair** : découverte automatique par broadcast UDP (port 47800), voix envoyée directement de PC à PC.
- **Latence** : PCM16 brut ou Opus 2,5 ms, WASAPI exclusif, jitter buffer adaptatif. Profils Ultra (< 10 ms), Compétitif, Qualité (réduction de bruit RNNoise) et Wi-Fi.
- **Équipes** : Rouge, Vert, Bleu, Jaune, Blanc, Noir, Rose, chacune avec son salon vocal et son salon textuel.
- **Salons vocaux** : créer, renommer, supprimer, réserver à son équipe, glisser-déposer des joueurs. Synchronisés entre tous les PC sans serveur.
- **Salons textuels** : texte et images, historique enregistré sur chaque PC et resynchronisé entre PC.
- **Notifications** : bulle sans vol de focus et sons mélangés dans le flux audio, désactivables.
- **Interface** : façon Discord, push-to-talk global, volume et mute par personne, ping et stats réseau.
- Aucune mise à jour automatique, aucune connexion à internet.

## Utilisation

Télécharger la dernière [release](../../releases/latest) :

- **`LanppartVocal-Setup-x.y.z.exe`** (recommandé) : installe dans le dossier de ton choix (par défaut `C:\Program Files\Lanppart\Lanppart Vocal`), crée le raccourci sur le Bureau et configure le pare-feu.
- **`LanppartVocal-x.y.z-portable.zip`** : à décompresser, lancer `autoriser-pare-feu.cmd` une fois, puis `LanppartVocal.exe`.

Tous les PC doivent être sur le même sous-réseau. Détails dans [distrib/LISEZ-MOI.txt](distrib/LISEZ-MOI.txt).

## Mises à jour

Au démarrage, l'appli interroge la dernière release de ce dépôt (une seule requête, silencieuse sans internet). Si une version plus récente existe, un bandeau propose de l'installer : l'installateur est téléchargé, vérifié (SHA-256), lancé en mode silencieux, puis l'appli redémarre. Désactivable dans Paramètres > Mises à jour.

Pour publier une version : augmenter `<Version>` dans `LanppartVocal.csproj`, lancer `build.ps1`, puis créer une release GitHub avec le tag `vX.Y.Z` et y joindre les deux fichiers de `dist\`. Le nom de l'installateur doit contenir `Setup` et finir par `.exe`.

## Compiler

C# .NET 10 WinForms + WebView2 (interface dans `wwwroot/`). Nécessite le SDK .NET 10 et [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`).

```
powershell -ExecutionPolicy Bypass -File build.ps1
```

Produit `publish\` (version portable) et `dist\` (zip portable + installateur).
