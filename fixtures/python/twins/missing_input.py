def Snapped(value: float, step: float) -> {"snapped": float}:
    return {"snapped": Round_Float(N=value / step) * step}


with graph("Loose"):
    half = Snapped(value=3)
    whole = Snapped(value=3, step=1, extra=2)
