# Hevc2Gif

Convertit des vidéos en GIF, en WebP animé ou en WebM par lot, sous Windows : on glisse les fichiers dans la fenêtre, on clique sur « Lancer ».

[English version](README.md)

Pensé pour de courtes vidéos HEVC (captures d'écran, animations d'interface), il accepte tout ce que ffmpeg sait lire.

![Fenêtre de Hevc2Gif](apercu.png)

## Téléchargement

Prendre `Hevc2Gif-x.y.z.zip` sur la page des [releases](https://github.com/DweEroz/hevc2gif/releases/latest) et l'extraire dans un dossier. L'archive contient `Hevc2Gif.exe` et gifsicle. S'il manque ffmpeg, Hevc2Gif propose de l'installer au premier lancement.

L'exécutable n'est pas signé : au premier lancement, Windows peut afficher un avertissement SmartScreen.

## Utilisation

1. Lancer `Hevc2Gif.exe`.
2. Glisser des vidéos ou des dossiers entiers dans la fenêtre.
3. Cliquer sur « Lancer ».

Les fichiers convertis sont écrits à côté de chaque vidéo, ou dans un dossier commun au choix. Les réglages sont mémorisés d'une session à l'autre.

Un double-clic sur une ligne terminée ouvre le dossier du fichier converti ; sur une ligne en erreur, il affiche le message complet.

L'interface est en français quand Windows est en français, en anglais sinon. Pour forcer une langue, lancer `Hevc2Gif.exe --lang fr` ou `Hevc2Gif.exe --lang en` (depuis un raccourci, par exemple).

## Quel format choisir

| Format | Nature | Poids sur l'exemple ci-dessous | À utiliser quand |
|---|---|---|---|
| GIF | Image animée, 256 couleurs | 1,46 Mo | L'outil de destination n'accepte que des GIF. |
| WebP animé | Image animée, couleurs complètes | 0,62 Mo | L'outil accepte les images WebP mais pas les vidéos. S'insère comme une image. |
| WebM | Vidéo VP9, sans le son | 0,11 Mo | L'outil accepte les vidéos. S'insère avec une balise `<video autoplay loop muted playsinline>`. |

Exemple : une capture d'interface de 3,8 s en 1500 × 800 à 60 images/s (2,66 Mo en HEVC), convertie à 25 images/s en pleine largeur, qualité Équilibrée. Le WebM gardé à 60 images/s pèse 0,19 Mo.

Chaque format est encodé directement depuis la vidéo source, sans passer par un GIF intermédiaire.

Côté navigateurs, le WebM est lu par Safari sur Mac depuis 2021, mais sur iPhone et iPad seulement à partir d'iOS 17.4 (mars 2024).

## Réglages

| Réglage | Valeurs | Effet |
|---|---|---|
| Format | GIF, WebP animé, WebM | Voir ci-dessus. |
| Largeur | Originale, ou un nombre de pixels | Réduit la vidéo, sans jamais l'agrandir. C'est le réglage qui pèse le plus sur le poids. |
| Images/s | Originale, ou 10 à 50 | Jamais plus que la cadence de la source. En GIF, « Originale » est plafonnée à 50 : au-delà, les navigateurs ralentissent les GIF. |
| Qualité | Maximale, Équilibrée, Légère | GIF : choix du tramage (diffusion d'erreur, trame régulière, aucun). WebP : qualité 90, 80, 65. WebM : crf 24, 32, 40. |
| Compression | Aucune, Légère, Moyenne, Forte | GIF uniquement : allègement avec perte par gifsicle. « Légère » reste invisible à l'œil, les niveaux suivants peuvent laisser des traînées sur les fonds unis. |

Ordre de grandeur en GIF, sur le même exemple :

| Qualité | Sans compression | Compression légère |
|---|---|---|
| Maximale | 2,58 Mo | 1,71 Mo |
| Équilibrée | 2,34 Mo | 1,46 Mo |
| Légère | 2,11 Mo | 1,40 Mo |

Ces chiffres dépendent beaucoup du contenu : une vidéo filmée ou très détaillée donne des GIF bien plus lourds qu'une interface à aplats.

## Prérequis

- Windows 10 ou 11 (le .NET Framework 4 est déjà présent).
- [ffmpeg](https://ffmpeg.org/). S'il est absent, Hevc2Gif le signale au lancement et propose de l'installer avec winget (`winget install Gyan.FFmpeg`). À la main : cette même commande, ou `ffmpeg.exe` et `ffprobe.exe` posés à côté de l'exécutable.
- [gifsicle](https://www.lcdf.org/gifsicle/), facultatif, pour le réglage « Compression ». Il est fourni dans l'archive des releases. En compilant soi-même, télécharger le [portage Windows](https://eternallybored.org/misc/gifsicle/) et poser `gifsicle.exe` à côté de `Hevc2Gif.exe`. Sans lui, le réglage est simplement désactivé.

## Compilation

Double-cliquer sur `build.bat`. Il utilise le compilateur C# fourni avec Windows : rien à installer.

Pour assembler l'archive d'une release (exécutable, gifsicle, licences), avec `gifsicle.exe` posé à la racine du dépôt :

```
powershell -ExecutionPolicy Bypass -File dist\package.ps1 -Version 1.0.0
```

## Fonctionnement

Pour chaque vidéo :

1. ffprobe lit la cadence et le type de couleurs. Une source HDR est ramenée en SDR.
2. En GIF, une première passe ffmpeg calcule une palette de 256 couleurs sur toute la vidéo, une seconde encode le GIF avec cette palette, puis gifsicle allège le résultat si le réglage le demande.
3. En WebP animé et en WebM, une seule passe ffmpeg encode le fichier (libwebp, ou VP9 à qualité constante).
4. Le fichier est mis en place une fois entièrement écrit : un fichier existant n'est jamais remplacé par un fichier incomplet, et une vidéo source n'est jamais écrasée.

Plusieurs vidéos sont traitées en parallèle (jusqu'à 8, selon le processeur).

## Licence

[Mozilla Public License 2.0](LICENSE).

ffmpeg et gifsicle sont des outils tiers, chacun sous sa propre licence. Aucun binaire n'est versionné dans ce dépôt.

L'archive des releases contient gifsicle, sous [GNU General Public License version 2](dist/gifsicle-LICENCE.txt) ; son code source est joint à chaque release. Hevc2Gif le lance comme un programme séparé.
