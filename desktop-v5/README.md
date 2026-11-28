# Chapter Search PDF V5 — By Iarrhi

Navigateur + analyseur de séries + file de téléchargement → PDF.

## Lancer
1. Dézipper `Chapter-Search-PDF-V5-x64.zip`.
2. Double-cliquer `ChapterSearchPdfV5.exe`.
   Prérequis Windows : **.NET Desktop Runtime 8 (x64)** et **WebView2 Runtime** (déjà présents si la V4 marchait).
   Connexions/cookies de la V4 conservés. La file V4 est importée au premier lancement.

## Nouveautés V5
- Interface sombre moderne, logo, barre de titre sombre, en-tête avec état.
- **Pause / reprise réelles** par chapitre ou globale (Ctrl+P), y compris **après fermeture** : les pages déjà reçues sont gardées (cache), la reprise repart de la bonne page.
- Arrêter (garde les pages) ≠ Recommencer (repart de zéro).
- **Priorités** : en tête de file, monter, descendre, fin de file.
- Clic droit sur la file : toutes les actions, multi-sélection, copier URL, ouvrir la page.
- **Limite de vitesse** globale (Ko/s) — utile sur connexion lente.
- Téléchargements simultanés réglables (1–10), réessais automatiques, pages minimum.
- Qualité JPEG, largeur max des pages, niveaux de gris → PDF plus légers.
- Dossier de sortie, sous-dossier par série, modèle de nom `{serie} {chapitre} {numero} {date}`.
- Ajout d'URL par lot (copier-coller), sélection de chapitres par plage / filtre.
- Recherche multi-site avec choix des sources et filtre par langue ; taper un nom dans la barre d'adresse lance la recherche.
- Favoris ★, historique, page d'accueil, blocage pubs/pop-ups.
- Notifications, son de fin, action de fin de file (ouvrir dossier, fermer, éteindre le PC).
- Corrigé : PDF corrompus avec les scans JPEG en niveaux de gris (espace colorimétrique), « Reprendre tout » qui ne reprenait pas les tâches actives, file parfois non sauvegardée à la fermeture.
- Version LIGHT : 14 Mo au lieu de 123 Mo (fichiers inutiles retirés).

## Raccourcis
Ctrl+D PDF du chapitre • Ctrl+E analyser la série • Ctrl+Maj+D télécharger la suite • Ctrl+F recherche •
Ctrl+P pause/reprise globale • Ctrl+L adresse • Ctrl+O dossier • Ctrl+, paramètres • Espace pause/reprise sélection • Suppr retirer.

## Compiler soi-même (Windows)
`dotnet publish ChapterSearchPdf.csproj -c Release -r win-x64 --self-contained false -o out`
ou pousser le dossier sur GitHub : le workflow `.github/workflows/build.yml` produit l'appli (onglet Actions → artefact).

Données : `%LOCALAPPDATA%\ChapterSearchPdfV5` (réglages, file, cache, journaux).
