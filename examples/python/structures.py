rig = object("Rig")
hips = rig.slot("Hips")
spine = rig.slot("Spine")
rig.add(BipedRig, Bones={Hips: hips, Spine: spine})
rig.add(DynamicTypeVariable, Value=typeof(float3))
rig.add(ValueGradientDriver[float], Points=[
    struct(Position=0, Value=1),
    struct(Position=1, Value=2),
])
rig.add(BoxArrayMesh, Points=[float3(0, 0, 0), float3(1, 1, 1)])
rig.add(AlphaOverLifetimeLinearGradient, AlphaOverLifetime=[key(0, 1), key(1, 0)])
button = rig.add(TouchButton, struct())
arrow = rig.add(ArrowMesh, struct())
rig.add(TouchButton, Pressed=arrow.OnBakeMesh)
rig.add(AudioClipPlayer, playback=struct(Play=True, Loop=True, Speed=1.5))
rig.add(StripeMesh, Points=[StripePoint(float3(0, 0, 0), euler(0, 0, 0), 0.1), StripePoint(float3(0, 1, 0), euler(0, 90, 0), 0.05)])
rig.add(TubeMesh, Points=[TubePoint(float3(0, 0, 0), 0.1), TubePoint(float3(0, 1, 0), 0.02)])
