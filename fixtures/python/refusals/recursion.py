def Again(value: int) -> {"out": int}:
    return {"out": Again(value=value).out}
