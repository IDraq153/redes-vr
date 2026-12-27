"""ios_common — piezas compartidas por los emuladores IOS de REDES-VR (hito 6.4).

  parser.py    -> árbol de comandos, abreviaturas, '?', errores (genérico)
  store.py     -> JsonStore: <dir>/<equipo>.json con running/startup (escritura atómica)
  executors.py -> RecordingExecutor / DockerExecExecutor (argv sin shell, run/run_async)
  pipes.py     -> filtros '| include|exclude|begin|section'
  basic.py     -> configuración básica CCNA 1 (enable secret, banner, line, username,
                  service password-encryption, reloj) y su formato en la running-config
  commands.py  -> comandos básicos para los árboles de cada equipo
  session.py   -> BasicSessionMixin: login de consola, enable, manejadores básicos,
                  copy/write/erase
  macaddr.py   -> MAC IOS (0002.4a3b.1c01) <-> Linux (02:00:..), bridge_id de sysfs (hito 7a)
  sysfs.py     -> volcado 'ruta:valor' de /sys/class/net en un solo docker exec (hito 7a)
  parser.MacParam -> parámetro H.H.H (port-security, hito 7a)

Lo usan ios_sim (switch 2960) e ios_router (ISR 2911). Solo biblioteca estándar.
"""
__version__ = "0.2.0"
