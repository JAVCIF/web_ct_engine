# Web CT Engine — puente local. Se puede borrar sin problema ("Restaurar original").
init -999 python:
    import webct_bridge as _webct_bridge
    _webct_bridge.start(__WCT_PORT__, "__WCT_KEY__")
