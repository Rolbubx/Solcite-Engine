# Tools

## Version control (git)

The **up-arrow** button in the toolbar starts a repository, commits everything, sets the GitHub URL, pulls and
pushes. `cache/` and build folders are ignored. You need `git` on your PATH, signed in. **Save** first: only saved
work is committed.

### A new project on GitHub

Tick **Version Control** when you create a project (in the editor's **New project** tab or in Solcite Hub; it is off by
default). The new project is committed and pushed to a new **private** GitHub repository named `solcite-<project name>`.
Spaces and other characters GitHub refuses become `-`, and accents are dropped: "Mon été" gives `solcite-Mon-ete`.
The launcher shows the name before you create.

You need, once:

- `git`, with your identity: `git config --global user.name "Your Name"` and `git config --global user.email "you@example.com"`;
- [Git LFS](https://git-lfs.com);
- the [GitHub CLI](https://cli.github.com), signed in: `gh auth login`.

All of this is checked first. If something is missing, or the repository already exists, nothing is created. An
existing repository is never touched. If GitHub or the push fails later, the project and its local repository are kept,
and the message says which commands finish the job.

Images, models, sounds and videos are stored with [Git LFS](https://git-lfs.com) (the list is in the project's
`.gitattributes`); scripts, scenes and shaders stay ordinary text. The repository signs in to GitHub with the GitHub
CLI (a setting of that repository only). GitHub limits LFS storage and bandwidth for each account.

## Working together

One person presses the **cloud** button to host and gets a project ID and a 4-digit passkey. Up to 8 guests join
from **Join project**, in Solcite Hub or in the editor's launcher. On a local network the ID and passkey are enough;
otherwise give the host's address (`203.0.113.5`, or `203.0.113.5:9000` if the port is not 8777).

In the Hub, **Work in** picks the project you join from. Models, textures and scripts are not sent: pick your own copy of
the project if you have one (from git). Otherwise the Hub makes a new empty project, and uses it again when you join the
same ID. The Hub checks that a host answers before it starts the editor.

Over the internet, the host must let TCP port 8777 through their firewall and forward it in their router, or both of you
can join the same VPN (the safer choice, see below).

Objects, lights, water and the environment are shared live. Terrains, sounds and UI are not; share project files
with git. Ports: 8777 (TCP) and 8778 (UDP).

The connection is **encrypted** (TLS), so someone listening on the network cannot read it. The guest does not check
who the host is, though: someone able to intercept the connection could answer in the host's place. Across a network
you do not trust, use a VPN or an SSH tunnel. Everyone in a session needs a version of Solcite with encryption.

## Agents tab

Above the view, **Agents** opens a terminal in your project's folder and starts [Claude Code](https://claude.com/claude-code)
in it, already connected to the editor's MCP server (which is started if needed). Claude Code must be installed and
signed in. When it ends you are left in your shell; **Restart** starts over.

> ⚠️ Experimental. The agent can run **any C# code** on your computer through the editor.

| Keys | Effect |
|---|---|
| Shift+Enter | new line in Claude Code |
| Ctrl+C | copy the selection, or interrupt when nothing is selected |
| Ctrl+V | paste text |
| Mouse wheel | scroll back |

## AI clients (MCP server)

> ⚠️ Experimental. A client with the token can run **any C# code** on your computer. Keep it secret and stop the
> server when you are done.

Start it from the editor's **MCP** button or with `--mcp [port]` (default 8765). It listens on your machine only.

To connect Claude Code, press **Copy command** and run it in a terminal:

```bash
claude mcp add --transport http solcite http://127.0.0.1:8765/mcp --header "Authorization: Bearer <token>"
```

If you added it before tokens existed, run `claude mcp remove solcite` first. The token is in
`SolciteEngine/mcp-token` in your local app data; delete it to get a new one.

## MCP tools

| Tool | What it does |
|---|---|
| `execute_script` | runs a C# snippet (`scene` and `print` available) |
| `create_object` | adds a shape, decal or light |
| `set_properties` | changes an object, a script, a material or the Volume |
| `delete_object` | deletes by name or path |
| `get_tree` | the scene as JSON |
| `attach_component` | adds a script or light to an object |
| `create_script` | writes and compiles a script |
| `compile_game` | same as Save |
| `set_camera`, `focus_object` | move the editor camera |
| `screenshot` | a picture of the view |
| `get_logs` | recent log lines |
| `play`, `stop` | start and stop the game |
| `send_input` | hold keys, mouse or controller input while playing |
| `wait_and_capture` | wait, then object positions, new errors and a picture |
| `describe_type` | the settings of an object, component or Volume effect |

Refused requests: `401` bad token, `403` comes from a web page or wrong host, `413` over 4 MB, `415` not JSON.

## Command line

| Option | Effect |
|---|---|
| `--editor` / `--game` | force the mode |
| `--project <folder>` | open a project |
| `--new-project <folder> <name> [--animation] [--version-control]` | create a project (`--version-control`: with a private GitHub repository) |
| `--launcher` | show the launcher even with `--frames` |
| `--sandbox` | open the engine's own folder |
| `--setup` | run the first-launch setup |
| `--build-game` | build and exit |
| `--build-helper` | open the project's build window instead of the editor |
| `--render` | render a film; with `--render-size 1280x720`, `--render-fps`, `--render-seconds`, `--render-samples`, `--render-supersampling` |
| `--mcp [port]` | start the MCP server |
| `--menu <projects\|vcs\|collab\|join\|settings\|mcp\|build\|view\|packages\|input\|agents\|files>` | open a menu at start |
| `--nosplash` | no start-up screen |
| `--novsync` | no frame rate cap |
| `--frames N`, `--screenshot <file.png>` | quit after N frames, save the last one |
| `--camera x,y,z,tx,ty,tz` | fix the view |
| `--view <name>` | start in a debug view |
| `--saail [low\|medium\|high]`, `--asail [...]`, `--saail-fill` | indirect light |
| `--renderscale 0.7`, `--prepass`, `--off <name>`, `--gl41`, `--debug` | drawing options |
| `--testroom`, `--sea`, `--lights N`, `--meshes N`, `--dense N` | test scenes |

The built game accepts `--frames`, `--scene`, `--screenshot` and `--novsync`.

```bash
dotnet run --project SolciteEngine -c Editor -- --project Project-MyGame --menu vcs --frames 10 --screenshot vcs.png
```
