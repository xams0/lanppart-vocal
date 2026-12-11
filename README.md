# Lanppart Vocal

Vocal LAN ultra basse latence pour les événements Lanppart 3, façon Discord, 100 % hors ligne et sans serveur.

- **Pair-à-pair** : découverte automatique par broadcast UDP (port 47800), voix envoyée directement de PC à PC.
- **Latence** : PCM16 brut ou Opus 2,5 ms, WASAPI exclusif, jitter buffer adaptatif. Profils Ultra (< 10 ms), Compétitif, Qualité (réduction de bruit RNNoise) et Wi-Fi.
- **Interface** : salons vocaux, salon texte, push-to-talk global, volume et mute par personne, ping et stats réseau.
- Aucune mise à jour automatique, aucune connexion à internet.

## Utilisation

Télécharger le zip de la dernière [release](../../releases/latest), le décompresser sur chaque PC, lancer `autoriser-pare-feu.cmd` une fois, puis `LanppartVocal.exe`. Détails dans [distrib/LISEZ-MOI.txt](distrib/LISEZ-MOI.txt).

Tous les PC doivent être sur le même sous-réseau.

## Compiler

C# .NET 10 WinForms + WebView2 (interface dans `wwwroot/`).

```
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

Puis copier `distrib/*` dans `publish/` et supprimer les `*.xml` WebView2.
