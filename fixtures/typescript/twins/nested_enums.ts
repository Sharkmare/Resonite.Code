const panel = object("Panel");
panel.add(RectTransform);
panel.add(Button, { ColorDrivers: [{ TintColorMode: Direct }] });
panel.add(PointClusterMesh, { Colors: PerParticle });
panel.add(Button, { ColorDrivers: [{ TintColorMode: PerParticle }] });
panel.add(PointClusterMesh, { Colors: Direct });
