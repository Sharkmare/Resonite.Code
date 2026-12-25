rig = object("Rig")
hips = rig.slot("Hips")
rig.add(BipedRig, Bones={Hips: hips, Elbow: hips})
rig.add(BipedRig, Bones=[hips])
rig.add(DynamicTypeVariable, Value=typeof(Nothing))
rig.add(DynamicTypeVariable, Value=float3(0, 0, 0))
rig.add(ValueGradientDriver[float], Points=[
    struct(Position=0, Value=1),
    struct(Place=1, Value=2),
])
rig.add(ValueGradientDriver[float], Points=struct(Position=0))
rig.add(BoxArrayMesh, Points=[float3(0, 0, 0), 4])
rig.add(AlphaOverLifetimeLinearGradient, AlphaOverLifetime=[key(0, 1), key(1)])
rig.add(AudioClipPlayer, playback=struct(Play=1, Rate=2))
rig.add(AudioClipPlayer, playback=True)
rig.add(StripeMesh, Points=[StripePoint(float3(0, 0, 0), euler(0, 0, 0), 0.1), StripePoint(float3(0, 1, 0), 0.1)])
rig.add(TubeMesh, Points=[TubePoint(float3(0, 0, 0), True)])
