# Claude Usage Tray

Icône Windows qui affiche l'usage de ton forfait Claude dans la zone de notification.

## Prérequis

- Windows 10 ou 11 et le runtime .NET 10 Desktop
- Claude Code installé et connecté avec ton forfait : `claude auth login --claudeai`

## Utilisation

Lance `publish\ClaudeUsageTray.exe`. Si l'icône est cachée, ouvre le menu `^` près de l'horloge et glisse-la sur la barre des tâches.

- **Icône** : pourcentage de la limite de 5 heures. Vert, orange dès 75 %, rouge dès 90 %, gris si la valeur est inconnue ou n'a pas pu être rafraîchie.
- **Survol** : toutes les limites.
- **Clic gauche** : panneau détaillé.
- **Clic droit** : actualiser, ouvrir la page d'usage, lancer au démarrage, quitter.

Lecture toutes les 5 minutes. Avis à 75 % et à 90 %, une fois par période (de nouveau possible si l'app est relancée).

## Fonctionnement

L'app exécute la commande `/usage` de Claude Code sans consommer de jetons. Elle ne lit aucun identifiant. Le texte de `/usage` peut changer avec une mise à jour de Claude Code; l'analyse se trouve dans `src/UsageParser.cs`.

## Compiler et tester

```powershell
dotnet publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
dotnet run --project tests
```

Options de test : `--live`, `--render fichier.png`. Options de l'app : `--cli chemin`, `--timeout secondes`.

## Désinstaller

Décoche « Lancer au démarrage », choisis Quitter, puis supprime ce dossier et `%LOCALAPPDATA%\ClaudeUsageTray`.
