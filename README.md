# Porcelain

Control a Windows PC with your voice. Hold two keys and speak: Porcelain writes your words into the field you are in, or carries out what you ask. It can open and close apps, click, scroll, type, arrange windows, search the web and read out what is on the screen.

Speech is recognised on your own PC. The assistant that understands requests in your own words can run there too.

Porcelain recreates for Windows what [Ceramic](https://github.com/9ced176/ceramic) does on a Mac. It is a separate program written in C#, not a build of Ceramic.

> **Status: 0.1.2, an early version.** It was built on Linux and tested under Wine, with little use on real Windows PCs so far. See [What has been tested](#what-has-been-tested) before you rely on it.

## Start

You need 64-bit Windows 10 (version 2004 or later) or Windows 11, a microphone, and about 1 GB of free disk space. The built-in assistant needs about 3 GB more and 8 GB of memory, and is much faster with a graphics card.

1. Unzip the folder anywhere and run `Porcelain.exe`. The file is not signed, so Windows may show a warning. Choose **More info**, then **Run anyway**.
2. On the **Start** page, download a speech model (about 670 MB).
3. Hold **Ctrl+Alt**, say "What time is it?", and let go.

| Keys | What they do |
| --- | --- |
| Hold **Ctrl+Alt** | Dictate in a text field, or give a command anywhere else |
| **Ctrl+Alt+C**, keep holding | Give a command, even in a text field |
| **Ctrl+Alt+D** | Dictate with your hands free until you press Ctrl+Alt again |
| Tap **Ctrl+Alt** twice | Listen without holding keys. Say "start dictation", "finish dictation" or "stop listening" |
| **Ctrl+Alt+K** | Type a request instead of saying it |
| **Esc** | Cancel. Twice stops everything |

You can use Ctrl+Windows or the right Ctrl key instead.

## Things to say

- **Apps:** "open Word", "switch to Chrome", "quit Spotify"
- **Pointing:** "click Save", "double-click Report", "show me where Settings is"
- **Numbers and grid:** "show numbers", then "click 12". "Show grid", then "click 5"
- **Typing:** "type hello and press enter", "undo", "select all"
- **Reading:** "what's on my screen", "read this page", "read the selection"
- **Windows:** "maximize this window", "snap it to the left", "next desktop"
- **Web:** "search YouTube for piano music", "go to bbc.com"
- **Sound:** "pause the music", "turn it up", "mute"
- **Together:** "open Notepad and type hello"

With an assistant you can ask in your own words, such as "write a three item packing list for a beach trip" or "what does this error mean?".

## Choosing an assistant

Fixed commands work without one. In **Settings › Assistant** you can choose:

- **Built in.** Qwen3-VL runs on your PC, and nothing leaves it.
- **Gemini.** Google's online model. Paste an API key from [Google AI Studio](https://aistudio.google.com/apikey) and press **Save**, and Porcelain tests it. The default is `gemini-3.7-flash`, which Google [now answers with Gemini 3.8 Flash](https://ai.google.dev/gemini-api/docs/deprecations). With a free key, Google may use what is sent to improve its products, and [people may read it](https://ai.google.dev/gemini-api/terms).
- **Your own server.** Any server that speaks the OpenAI format, such as Ollama or LM Studio.
- **Claude.** Anthropic's online model. Enter an API key in Settings, or sign in once on your PC:

  ```bash
  ant auth login   # or set ANTHROPIC_API_KEY, ant CLI: https://platform.claude.com/docs/en/cli-sdks-libraries/cli/quickstart
  ```

  The default model, Claude Opus 5.6, needs an account with 30-day data retention. If it declines a request, Anthropic's servers pass the request to another Claude model.

An online assistant gets your request and the ones just before it. It can also get the text of the window, or a picture of it, if you turn those on. Both are off at first.

## When it asks first

Porcelain shows a card and waits for you to press **Allow** or say the phrase on the card before it:

- quits an app, or closes a window for the assistant
- presses a button such as Send, Delete, Buy or Submit
- types text that the assistant wrote, or presses keys the assistant chose that can send or delete
- opens a web address you did not name
- clicks something it found only by looking at a picture

It never types in password fields, and does not read or control password managers. It does not type in terminals unless you allow that. **Ask before every action** and **Guide mode** (points, never clicks) are in Settings.

## If the assistant doesn't start

**Settings › Assistant** says what is wrong, with buttons to try again and to show the log.

- **Graphics card without enough free memory:** Porcelain puts half of the model on it, and if that doesn't fit either, uses the processor. That is much slower. The Small model needs less, and an online assistant needs none.
- **Graphics driver that crashes:** Porcelain notices at its next start and turns off **Use the graphics card**.
- **"Windows couldn't load the assistant's engine":** install [Microsoft's Visual C++ runtime](https://aka.ms/vs/17/release/vc_redist.x64.exe). Porcelain brings its own copy, so this should be rare.

## Your data

- Sound is processed in memory and never saved or sent.
- Porcelain goes online to download the models you choose, to open pages you ask for, and to reach an online assistant if you set one up. It has no accounts, statistics or automatic updates.
- Settings are in `%APPDATA%\Porcelain`, models and a small log in `%LOCALAPPDATA%\Porcelain`. The log holds start-up times and errors, not what you say or type.
- Keys for online services are encrypted by Windows for your account.

## What has been tested

Tested under Wine with synthetic voices played into a virtual microphone:

- dictation by holding the keys and hands-free, with spoken punctuation and "new line"
- commands by voice and from the command box: typing, keys, quitting with a review, the grid, snapping a window, time and battery
- the built-in assistant writing text, with a review before it is typed
- the built-in assistant saying what a window shows, from a picture of it

Covered by automated tests: the command grammar, dictation rules, matching of control names, reviews, the assistant's plans, and sound conversion.

The built-in assistant is slow without a graphics card. On a test machine with four processor cores, the first request after starting the app took 70 to 74 seconds.

The Gemini connection was tested against prepared answers, and against Google's service with a key that isn't valid.

**Not tested, because Wine lacks them or no account was used:** a real answer from Gemini, finding and clicking controls by name, "show numbers", reading whole pages, text recognition in pictures, spoken answers, the list of installed apps, graphics card speed, real microphones, several monitors, Claude and other servers.

## Known limits

- Apps that tell Windows nothing about their controls can be used only by grid, or by the pointing model, which is often wrong and so always asks.
- Windows blocks Porcelain from apps that run as administrator, unless you choose **Restart as administrator** in its tray menu.
- Commands are in English. Dictation understands 25 European languages.
- Ceramic ignores words it is unsure it heard. The speech engine used here doesn't say how sure it is, so Porcelain can't do that.
- Not carried over from Ceramic: the parts for particular apps and services (Superhuman, Apple Mail, T3 Code, ESPN and Dia), control by other programs, learning new words by itself, and automatic updates.

## Build

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). The app can be built on Windows, Linux or macOS.

Run the tests:

```bash
dotnet test tests/Porcelain.Tests
```

Make the folder with `Porcelain.exe`:

```bash
dotnet publish src/Porcelain.App -c Release -o out/Porcelain
```

| Folder | What is in it |
| --- | --- |
| `src/Porcelain.Core` | Commands, dictation rules, reviews and plans. No Windows code, so it can be tested anywhere |
| `src/Porcelain.Engine` | Speech recognition, assistant models and downloads |
| `src/Porcelain.App` | Windows: keys, microphone, controls, screen, and the user interface |
| `tests/Porcelain.Tests` | Automated tests |

## Licence

[MIT](LICENSE). The rules for commands, dictation and reviews are based on Ceramic, which is also MIT. See [NOTICE.md](NOTICE.md) for it, the libraries and the models.
