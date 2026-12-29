# Animation

## Animated models

Import a model with bones and animations (FBX, glTF/GLB or DAE, from Mixamo or Blender for example). Add an
**Animator** to the object and press Play. Models with only moving parts (a fan, a door) work too.

![The Animator in the Inspector](images/animator.png)

| Setting | Meaning |
|---|---|
| `Clip` | animation played at start (empty: the first one) |
| `Speed`, `Loop`, `Paused` | playback; a negative speed plays backwards |
| `FadeTime` | seconds to blend between clips |
| `PlayOnStart` | start the clip with the scene |
| `RootMotion`, `RootBone` | the animation moves the object |

## Switching clips

```csharp
public class Hero : Script
{
    public override void OnStart()
    {
        var animator = Self.GetScript<Animator>()!;
        animator.AddEvent("Run", 0.25f, () => Game.Log("left foot"));
        animator.ClipFinished += clip => { if (clip == "Attack") animator.Play("Idle"); };
    }

    public override void OnUpdate(float dt)
    {
        var animator = Self.GetScript<Animator>()!;
        if (Game.IsKeyDown(Keys.Space)) animator.Play("Attack", loop: false);
        else if (animator.CurrentClip != "Attack" || !animator.IsPlaying)
            animator.Play(Game.IsKeyDown(Keys.W) ? "Run" : "Idle");
    }
}
```

`Play` blends from the current clip. Asking for the clip already playing does not restart it.
Also: `Stop()`, `Seek(seconds)`, `Clips`, `CurrentClip`, `Time`, `NormalizedTime`, `IsPlaying`, and
`TryGetBonePosition("RightHand", out var position)` to hang something on a bone.

Limits: 128 bones per mesh, 4 bones per vertex.

## Walk to run

`Blend` mixes two looping clips: 0 is all the first, 1 all the second, anything between is a jog. The two stay
in step, and a change of amount is eased.

```csharp
var animator = Self.GetScript<Animator>()!;
animator.Blend("Walk", "Run", Game.IsKeyDown(Keys.LeftShift) ? 1f : 0f, fade: 0.4f);
```

## Attack while walking

`PlayLayer` plays a clip on one bone and everything under it, over what the rest of the body does.

```csharp
var animator = Self.GetScript<Animator>()!;
animator.Play("Walk");
if (Game.IsKeyDown(Keys.Space)) animator.PlayLayer("Attack", "Spine");   // the legs keep walking
```

- The bone is usually the lowest one of the back (`mixamorig:Spine` in a Mixamo model).
- It fades in, and out at the end of a clip that does not loop. `loop: true` keeps it until `StopLayer`.
- `ClipFinished` and `AddEvent` work for it too. `LayerClip` names what is playing.
- The object's movement (`RootMotion`) comes from the clip underneath.

## Root motion

Some walks and rolls really travel. Tick `RootMotion` and the object goes along, so feet do not slide.

- `RootBone` empty means the top bone that the animations move.
- An "in place" animation has nothing to give (in Mixamo, untick **In Place**).
- With a non-kinematic Rigidbody, the body receives the speed, so it still falls and bumps.

To move it yourself, listen to `RootMoved`:

```csharp
var animator = Self.GetScript<Animator>()!;
animator.RootMotion = true;
animator.RootMoved += (move, turn) =>   // metres, and degrees around the vertical
{
    Self.MoveAndSlide(move, 0.5f);
    Self.RotateY(turn);
};
```

## Inverse kinematics

Two components bend bones after the animation. `Target` is an object's name (`TargetPosition` in code),
`Weight` goes from 0 to 1.

**TwoBoneIK** makes a hand or a foot reach a point.

| Setting | Meaning |
|---|---|
| `Bone` | the hand or foot |
| `MiddleBone`, `UpperBone` | empty: the two bones above `Bone` |
| `BendTarget` | where the elbow or knee points |
| `KeepRotation` | keep the hand or foot's direction |
| `PlantOnGround` | lift a foot onto stairs and slopes |
| `FootHeight`, `StepHeight` | ankle height, highest step (m) |

**LookAtIK** turns a head: `Bone`, `MaxAngle`, `Speed` (0 = at once) and `Forward`, the way the model faces:
(0, 0, -1), or (0, 0, 1) for most Mixamo models.

```csharp
Self.AddScript(new TwoBoneIK { Bone = "RightHand", Target = "Handle" });
Self.AddScript(new TwoBoneIK { Bone = "LeftFoot", PlantOnGround = true });
Self.AddScript(new LookAtIK { Bone = "Head", Target = "Player", Forward = Vector3.UnitZ });
```

`PlantOnGround` only lifts a foot; it does not lower the hips. IK runs in `OnLateUpdate`.

## Blend shapes

Blend shapes (shape keys, morph targets) bend a mesh without bones: a smile, a blink. Use the sliders in the
Animator, or:

```csharp
var animator = Self.GetScript<Animator>()!;
animator.SetBlendShape("Smile", 0.8f);   // 0 to 1; false if there is no such shape
animator.ClearBlendShape("Smile");       // give it back to the animation
```

`BlendShapes` lists the names and `GetBlendShape(name)` reads one. In a model with shapes or bones, no part is
instanced or cut into clusters: keep big scenery in its own file.

## Collisions that follow the animation

An object with `Mesh` collision is solid where you see it: an opening gate lets you through, a moving lift carries
things. Bones, IK and blend shapes count; wind does not.

- For a character's body, choose `Capsule` (or `Box`, `Sphere`): it keeps the rest pose size and costs nothing.
- A moving Rigidbody with `Mesh` keeps the hull of the rest pose. A kinematic one follows the animation.
- A fast thin limb can miss a small object.
- Each character of 50,000 triangles with something close costs a few milliseconds a frame.
- Water, the navigation mesh and light probes see the rest pose.

Looking for films? See [Animation films](Animation-Films.md).
