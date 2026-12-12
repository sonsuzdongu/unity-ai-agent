# Sonsuzdongu Unity AI Agent (BYOK)

An AI agent inside the Unity Editor. You tell it what you want in a chat window and it does the work in the
open project: builds scenes, writes and fixes scripts, plays and tests the game, imports assets, and generates
3D models, images and sound.

Bring your own keys: requests go straight from the editor to the services you choose and are billed to your
accounts. Keys stay on your computer (Unity's EditorPrefs). They are never saved in the project or in builds.

## See it in action

[![Unity AI Agent showcase: watch it on YouTube](Documentation~/showcase.jpg)](https://youtu.be/ofVysak2Sbg)

A small hiking scene built from nine prompts: a hill and trail at sunset, trees, a third-person controller, a generated
and rigged hiker, a waving flag with a generated design, ambience and music. The project is on GitHub:
[yuxel/unity-ai-agent-demo](https://github.com/yuxel/unity-ai-agent-demo).

## Installation

Requires Unity 6.3 or 6.7.

1. Open the **Package Manager**, click **+** and choose **Install package from git URL…**
2. Paste this URL and click **Install**:

   ```
   https://github.com/sonsuzdongu/unity-ai-agent.git
   ```

   Or add this line to `Packages/manifest.json`:

   ```json
   "com.sonsuzdongu.unityaiagent": "https://github.com/sonsuzdongu/unity-ai-agent.git"
   ```

3. Unity installs the dependencies (Newtonsoft JSON, glTFast, meshopt decompress) by itself.
4. The **AI Agent** window opens by itself, docked next to the Inspector. Later you can open it from
   **Window › AI Agent** (Cmd/Ctrl+Shift+J).
5. Add your keys in **Unity › Settings › AI Agent** on macOS (**Edit › Preferences › AI Agent** on Windows).

![Installing the AI Agent from a git URL](Documentation~/installation.gif)

High-resolution version: <https://youtu.be/H8cgaJG8Bt0>

## What it can do

<!--
  Feature video goes here (to be added).
  Put the video or GIF in Documentation~/ and link it here, for example:
  ![What the AI Agent can do](Documentation~/features.gif)
-->

*Video coming soon.*

## Services

- **Claude** (Anthropic): the main chat model. Each chat picks its model and effort in the window header,
  for example "Claude Opus 5.5 - High".
- **OpenAI-compatible services**: OpenAI, OpenRouter, Google Gemini, DeepSeek, Mistral, xAI, and local
  Ollama or LM Studio.
- **Cloudflare**: Workers AI and AI Gateway.
- **fal.ai**: 3D models, images and textures, rigging and animation, and ElevenLabs' sound models.
- **ElevenLabs**: sound effects, voices and music.
- **Tripo Studio** over MCP, with browser sign-in instead of a key: 3D models, rigging and retexturing.
- **Blender** over MCP.
- **Poly Haven**: free CC0 textures, skies and models. No key needed.
- **Unity Asset Store**: your own packages; free ones once you click "Add to My Assets".

To choose which service does each job, go to **Preferences › AI Agent › Assets and sound**. Paid tools always
ask first and show the price or credits.

## More

- [Reference](Documentation~/Reference.md): tools, chat window, MCP servers, sandbox, project files, how it
  works, adding a tool.
- [TODO.md](TODO.md): open work and known gaps.
- [Third Party Notices.md](Third%20Party%20Notices.md)

## License

Copyright 2026 Sonsuzdongu. Licensed under the [Apache License, Version 2.0](LICENSE.md). Third-party parts keep
their own licenses, listed in [Third Party Notices.md](Third%20Party%20Notices.md).
