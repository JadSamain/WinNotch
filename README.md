# WinNotch

Un notch en haut de l'écran Windows : musique, fichiers épinglés, captures, presse-papiers, appels et notifications Discord.

## Lancer

`publish\WinNotch.exe`. Survole la pilule noire en haut de l'écran pour l'ouvrir. Clic droit, « Quitter » pour l'arrêter.

Au démarrage de Windows : `Win+R`, `shell:startup`, puis glisse-y un raccourci vers `WinNotch.exe`.

## Discord

Ouvre le notch, « Connecter Discord », puis accepte dans Discord. À faire une seule fois.

Pour utiliser une autre application Discord : sur https://discord.com/developers/applications, crée-la, ajoute la redirection `http://localhost` et active « Public Client » dans OAuth2, puis remplace `DiscordClientId` dans `src/WinNotch/App.xaml.cs`.

## Données

Dans `%USERPROFILE%\.winnotch` : `pins.json` (épingles) et `discord.bin` (jeton chiffré). Le presse-papiers et les notifications ne sont jamais écrits sur disque.

## Développer

```powershell
dotnet test tests/WinNotch.Tests
dotnet publish src/WinNotch -c Release -r win-x64 --self-contained false -o publish
```

Quitte le notch avant de publier : Windows verrouille l'exe en cours d'exécution.
