# WinNotch

Un notch en haut de l'écran Windows : musique, fichiers épinglés, captures, presse-papiers, appels et notifications Discord.

## Installer

Télécharge le zip de la [dernière version](https://github.com/JadSamain/WinNotch/releases/latest), décompresse-le et lance `WinNotch.exe`. Rien d'autre à installer. Il faut Windows 10 (2004) ou 11, en 64 bits.

L'appli n'est pas signée, donc Windows affiche un avertissement au premier lancement : « Informations complémentaires », puis « Exécuter quand même ».

Clique sur la pilule noire en haut de l'écran pour l'ouvrir, éloigne la souris pour la refermer. Clic droit, « Quitter » pour l'arrêter.

Au démarrage de Windows : `Win+R`, `shell:startup`, puis glisse-y un raccourci vers `WinNotch.exe`.

## Musique

Le notch suit le dernier lecteur lancé. Fais glisser la barre pour avancer ou reculer. Sans ouvrir le notch, survole les barres animées : elles deviennent un bouton pause.

Apple Music refuse les déplacements demandés par Windows : le notch bouge donc le curseur de sa fenêtre, qui doit rester ouverte (réduite, ça marche).

## Contrôles

Son et luminosité de l'écran, plus Wi-Fi, Bluetooth et mode avion sur les PC qui en ont. Les appareils Bluetooth connectés y sont listés, avec leur batterie quand ils la donnent.

Windows n'offre aucun moyen commun de régler le rétroéclairage du clavier : chaque marque a le sien, il n'est donc pas dans le notch.

Sur un PC portable, la batterie s'affiche en haut du notch ouvert. Brancher le chargeur ou connecter un appareil Bluetooth affiche une petite animation.

## Veille

Molette vers le haut sur le notch : il se réduit à un trait. Molette vers le bas ou clic : il revient.

## Discord

Ouvre le notch, « Connecter Discord », puis accepte dans Discord. À faire une seule fois.

Discord réserve le contrôle des appels au propriétaire de l'application et aux testeurs qu'il invite (portail développeur, « App Testers »). Pour tous les autres, la connexion est refusée : le reste du notch fonctionne normalement.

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

Pour sortir une version, GitHub la fabrique et la publie à partir d'une étiquette :

```powershell
git tag v1.0.0
git push origin v1.0.0
```

## Polices

[Bricolage Grotesque](https://github.com/ateliertriay/bricolage) et [Figtree](https://github.com/erikdkennedy/figtree), sous licence SIL Open Font License (textes dans `src/WinNotch/Fonts`).
