# WinNotch

Un notch en haut de l'écran Windows : musique, fichiers épinglés, captures, presse-papiers, appels et notifications Discord.

## Lancer

`publish\WinNotch.exe`. Clique sur la pilule noire en haut de l'écran pour l'ouvrir, éloigne la souris pour la refermer. Clic droit, « Quitter » pour l'arrêter.

Au démarrage de Windows : `Win+R`, `shell:startup`, puis glisse-y un raccourci vers `WinNotch.exe`.

## Musique

Le notch suit le dernier lecteur lancé. Fais glisser la barre pour avancer ou reculer. Sans ouvrir le notch, survole les barres animées : elles deviennent un bouton pause.

Apple Music refuse les déplacements demandés par Windows : le notch bouge donc le curseur de sa fenêtre, qui doit rester ouverte (réduite, ça marche).

## Discord

Ouvre le notch, « Connecter Discord », puis accepte dans Discord. À faire une seule fois.

Pour utiliser une autre application Discord : sur https://discord.com/developers/applications, crée-la, ajoute la redirection `http://localhost` et active « Public Client » dans OAuth2, puis remplace `DiscordClientId` dans `src/WinNotch/App.xaml.cs`.

## Paroles

Le bouton « Paroles » est éteint par défaut. Allumé, il envoie le titre et l'artiste en cours à https://lrclib.net pour trouver les paroles synchronisées. Le choix est mémorisé.

## Données

Dans `%USERPROFILE%\.winnotch` : `pins.json` (épingles), `discord.bin` (jeton chiffré), `lyrics.on` (présent si les paroles sont allumées) et `errors.log` (erreurs éventuelles). Le presse-papiers et les notifications ne sont jamais écrits sur disque.

## Développer

```powershell
dotnet test tests/WinNotch.Tests
dotnet publish src/WinNotch -c Release -r win-x64 --self-contained false -o publish
```

Quitte le notch avant de publier : Windows verrouille l'exe en cours d'exécution.
