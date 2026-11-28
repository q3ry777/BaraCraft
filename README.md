# BotFabricate

Barotrauma plugin: a crew order **Fabricate** — the bot walks to a fabricator and crafts the chosen item.

- The recipe list in the order menu is chosen in-game, in the mod settings (host / ManageSettings only) and synced to everyone.
- Any player can give the order.
- Ingredients: the fabricator takes them from its input slot, from containers linked to it in the sub editor,
  and from the bot's own inventory. The bot does **not** search the sub (yet).

## Build

GitHub: push to `main` (or run the workflow manually) — *Actions → Build mod → Artifacts → BotFabricate.zip*.
Tag `v0.2.0` — the zip is attached to a GitHub Release.

Local: copy `UserBuildData.props.example` to `UserBuildData.props`, set `ModDeployDir` to your `LocalMods`, open `WindowsSolution.sln`.

## Install

Unzip so that you get `LocalMods/BotFabricate/filelist.xml`, then enable the mod in the game.

Based on https://github.com/FakeFishGames/BaseBaroPlugin
