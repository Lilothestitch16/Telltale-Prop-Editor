# Telltale Prop Editor

Edits PropertySet (`.prop`) files of Telltale Tool games. Needs Windows 10 or 11 (.NET Framework 4, already included).

## Use

1. Open a `.prop` file, or drop it on the window. Files inside `.ttarch2` archives must be extracted first.
2. Select an item on the left and edit it on the right. Enter or leaving the box applies a change, Esc restores the old text.
3. Save. The first save keeps the original as `<name>.prop.bak`.

File and property names are stored in the game files only as hashes. Type the normal name (`sk54_kenny203_head.d3dmesh`) and the
editor hashes it. Names it cannot identify appear as `0x` plus 16 hex digits. **Tools > Learn names from a game folder**
reads the file names of your extracted game and uses them to identify more hashes.

To swap a mesh, change its entry in `D3D Mesh List`, and make sure a bool property `Mesh <mesh name> - Visible` exists for the new mesh.

## States

A state is a named set of properties that replace the normal ones while it is active, for example `bloody` or `headDamageA`.
They are stored in the `States` property.

- **Add state** (toolbar, or Ctrl+T) creates a state, empty or as a copy of another one. It also creates `States` if the file has none.
- Select `States` in the tree to see and edit the values of all states together.
- Select one state to rename, duplicate or delete it, or to choose what it changes:
  - **Override a property** copies a property of this file into the state. Bool properties are flipped straight away.
  - **Add texture** adds a texture (see below).
  - **Add new property** adds any property by name and type.
- **Add texture** is also on the toolbar, in the right-click menu and on Ctrl+Shift+T. Choose a state, or
  **Always** to set it for the character outside any state, then the texture to replace and the new
  `.d3dtx` file. The list shows the texture properties used by the file's states, such as `sk54_kenny202_body - Diffuse Texture`, and then
  guesses made from the mesh names. A guess only works if the mesh really has a material of that name. A state can hold one texture per
  property, but any number of properties. The new `.d3dtx` file itself must exist in the game's archives.
- **Move up** and **Move down** (toolbar, right-click menu, Alt+Up and Alt+Down) change the order of states, of properties of the same type,
  of parents and of list items. The game's own files keep states sorted by name and properties sorted by hash.
- **Duplicate** (toolbar, right-click menu, Ctrl+D) copies a property, state, map entry or list item. Two properties in one place cannot have
  the same name, so it asks for the new name, and for the new value.
- To take a property out of a state, select it under the state in the tree and press Delete.

The file only defines states. Something in the game, normally a script, has to switch to a state by its name before it is visible.

## Other tools

**Tools > Verify a folder** opens every `.prop` in a folder and checks that writing it back changes no byte. It modifies nothing.

Command line: `TelltalePropEditor.exe --dump in.prop out.txt` `--verify <file or folder> report.txt` and `--checkmod <folder, .zip or .rar> report.txt`.

**Tools > Fix episode clashes in a mod** finds files that a mod contains in different versions for different episodes. The Telltale Script
Editor keeps all archives of a mod loaded in every episode with the same priority, so one version is used everywhere (for example, Kenny wears
his bandage too early). There are two fixes:

- **Use each version only in its own episode** (recommended) keeps all changes. It edits the mod's `_resdesc_` load scripts so that each archive is
  mounted inside its episode (`logicalDestination = "<WalkingDead203>"`) instead of in the location shared by all episodes (`<>`).
- **Remove from the mod** deletes the file from the mod's archives. The game uses its own version and the changes in the removed file are lost.

It works on two kinds of input:

- **In a folder**: changes the files there and keeps the originals as `.bak`.
- **In a .zip or .rar file**: writes a new archive (`<name>_fixed`) and leaves the original alone. Everything else in the archive is kept, and the
  result is read back and compared before it is saved. The mod may be in a subfolder. If an archive holds several versions of a mod in different
  folders, each is checked by itself. `.rar` files can be opened without WinRAR, but only WinRAR can create them: without it, the result is
  saved as `.zip`. Archives with a password have to be extracted first. For a split `.rar`, choose the first part; the result is a `.zip`.

The game's own archives and scripts are never changed. Run the tool again after rebuilding the mod.

## Limits

- MSV6 and MSV5 files only. MSV5 has not been tested on a real file. Older MTRE/MBIN files and compressed sections are refused.
- If a file contains a type the editor does not know, that part and everything after it in the same property set is kept as raw bytes.
- Only the CRC64 of a name can be checked, so the upper/lower case of recovered file names is a guess. The game ignores case.

- `.ttarch2` support covers uncompressed archives, as made by the Telltale Script Editor. Load scripts are supported for The Walking Dead: The Telltale Definitive Series only.

## Build

Run `build.bat`. It uses the C# compiler that ships with Windows. The code is C# 5, so newer syntax will not compile with it.

| File | Contents |
|---|---|
| `src/PropFile.cs` | Reading, writing, values, property sets |
| `src/Types.cs` | Type layouts, loaded from `data/types.txt` |
| `src/Names.cs` | CRC64 and the name database (`data/names.txt`) |
| `src/MainForm.cs`, `src/Dialogs.cs` | User interface |
| `src/ModCheck.cs` | `.ttarch2` archives and the episode clash fix |
| `src/ModPackage.cs` | Mods in `.zip` and `.rar` files |
| `src/GameScript.cs` | Encoded `_resdesc_` load scripts |
| `src/Program.cs` | Start-up, command line, folder verification |
| `lib/SharpCompress.dll` | Reads `.rar`. Version 0.24, built unchanged from source, stored inside the `.exe` |
| `FORMAT.md` | File format description |
