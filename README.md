# Lanppart Vocal

Vocal LAN ultra basse latence pour les événements Lanppart 3, façon Discord, 100 % hors ligne et sans serveur.

- **Pair-à-pair** : découverte automatique par broadcast UDP (port 47800), voix envoyée directement de PC à PC.
- **Latence** : PCM16 brut ou Opus 2,5 ms, WASAPI exclusif, jitter buffer adaptatif. Profils Ultra (< 10 ms), Compétitif, Qualité (réduction de bruit RNNoise) et Wi-Fi.
- **Équipes** : Rouge, Vert, Bleu, Jaune, Blanc, Noir, Rose et Admins (arc-en-ciel, salon vocal caché des autres équipes), chacune avec son salon vocal et son salon textuel.
- **Salons vocaux** : créer, renommer, supprimer, réserver à son équipe, glisser-déposer des joueurs. Synchronisés entre tous les PC sans serveur.
- **Photos de profil** : 10 avatars par défaut livrés avec l'appli, ou import de sa photo avec recadrage (256 px, JPEG). Seul le nom de la photo voyage dans l'annonce UDP ; l'image est demandée une fois en TCP à son propriétaire et vérifiée par empreinte SHA-256. Avatars créés à partir des [Fluent Emoji](https://github.com/microsoft/fluentui-emoji) de Microsoft (MIT, voir `wwwroot/img/avatars/LICENCE.txt`).
- **Salons textuels** : texte et images, historique enregistré sur chaque PC et resynchronisé entre PC.
- **Notifications** : bulle sans vol de focus et sons (arrivée, départ, message, message d'un Admin) mélangés dans le flux audio, désactivables.
- **Fenêtre** : comme Discord, la croix range l'appli dans les icônes cachées (zone de notification) au lieu de couper le vocal ; clic sur l'icône pour rouvrir, clic droit pour couper le micro, la sourdine ou quitter. Relancer l'appli rouvre la fenêtre existante. Réglable dans Paramètres > Fenêtre.
- **Interface** : façon Discord, push-to-talk global, volume et mute par personne, ping et stats réseau.
- Le vocal ne passe jamais par internet ; seules les mises à jour interrogent GitHub.

## Utilisation

Télécharger la dernière [release](../../releases/latest) :

- **`LanppartVocal-Setup-x.y.z.exe`** (recommandé) : installe dans le dossier de ton choix (par défaut `C:\Program Files\Lanppart\Lanppart Vocal`), crée le raccourci sur le Bureau et configure le pare-feu.
- **`LanppartVocal-x.y.z-portable.zip`** : à décompresser, lancer `autoriser-pare-feu.cmd` une fois, puis `LanppartVocal.exe`.

Tous les PC doivent être sur le même sous-réseau. Détails dans [distrib/LISEZ-MOI.txt](distrib/LISEZ-MOI.txt).

## Mises à jour

Automatiques, comme sur Discord (désactivables dans Paramètres > Mises à jour) :

- **Au lancement** : l'appli interroge la dernière release de ce dépôt (2,5 s max, silencieux sans internet). Si une version plus récente existe, le zip portable est téléchargé, vérifié (SHA-256), décompressé dans `%LOCALAPPDATA%\LanppartVocal\update\`, puis la nouvelle version se copie dans le dossier de l'appli et la relance.
- **Pendant l'utilisation** : vérification toutes les 30 min, téléchargement en arrière-plan limité à ~4 Mbit/s, installation au lancement suivant (jamais en pleine partie).
- L'installateur donne aux utilisateurs le droit de modifier le dossier de l'appli, pour que la mise à jour se fasse sans demande administrateur. Une installation sans ce droit se met à jour en lançant l'installateur en mode très silencieux.

Pour publier une version : augmenter `<Version>` dans `LanppartVocal.csproj`, lancer `build.ps1`, puis créer une release GitHub avec le tag `vX.Y.Z` et y joindre les deux fichiers de `dist\`. Le nom de l'installateur doit contenir `Setup` et finir par `.exe`, celui du zip finir par `-portable.zip`.

Sons d'interface : les MP3 de `SoundDesign\` sont convertis une fois pour toutes en PCM 16 bits mono 48 kHz (`Assets\sounds\*.pcm`, volumes égalisés) et intégrés à l'exe.

## Compiler

C# .NET 10 WinForms + WebView2 (interface dans `wwwroot/`). Nécessite le SDK .NET 10 et [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`).

```
powershell -ExecutionPolicy Bypass -File build.ps1
```

Produit `publish\` (version portable) et `dist\` (zip portable + installateur).
