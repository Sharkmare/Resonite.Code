const rig = object("Rig");
const hips = rig.slot("Hips");
const spine = rig.slot("Spine");
rig.add(BipedRig, { Bones: new Map([[Hips, hips], [Spine, spine]]) });
rig.add(DynamicTypeVariable, { Value: typeof float3 });
rig.add(ValueGradientDriver<float>, {
  Points: [
    { Position: 0, Value: 1 },
    { Position: 1, Value: 2 },
  ],
});
rig.add(BoxArrayMesh, { Points: [float3(0, 0, 0), float3(1, 1, 1)] });
rig.add(AlphaOverLifetimeLinearGradient, { AlphaOverLifetime: [key(0, 1), key(1, 0)] });
const button = rig.add(TouchButton, {});
const arrow = rig.add(ArrowMesh, {});
rig.add(TouchButton, { Pressed: arrow.OnBakeMesh });
rig.add(AudioClipPlayer, { playback: { Play: true, Loop: true, Speed: 1.5 } });
rig.add(StripeMesh, { Points: [StripePoint(float3(0, 0, 0), euler(0, 0, 0), 0.1), StripePoint(float3(0, 1, 0), euler(0, 90, 0), 0.05)] });
rig.add(TubeMesh, { Points: [TubePoint(float3(0, 0, 0), 0.1), TubePoint(float3(0, 1, 0), 0.02)] });
