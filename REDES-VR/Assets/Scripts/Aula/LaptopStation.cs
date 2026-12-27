// =============================================================================
// LaptopStation.cs  -  REDES-VR (Fase 5, hito 5.4)
// Va en la raiz de cada laptop del aula (Laptop_PC01..PC10). Lo coloca el builder
// "REDES-VR > Montar aula (escena abierta)".
//
// - Apuntar a la pantalla con el rayo y hacer clic (gatillo en VR / clic en el simulador) pide al
//   LaptopTerminalManager una consola para esta laptop (nodo pcN).
// - Mientras no tiene sesion, la pantalla muestra un letrero fijo ('idleScreen'): NO hay conexion
//   abierta ni scripts por fotograma en las laptops en reposo.
// - Sin red ni Update(): solo un listener del XRSimpleInteractable.
//
// Inspector (lo rellena el builder):
//   screenAnchor   -> "Pantalla_Terminal" (centro de la pantalla; +Z hacia DENTRO de la pantalla, Y arriba)
//   keyboardAnchor -> "Pos_Teclado" (sobre la mesa, +Z hacia el usuario)
//   idleScreen     -> canvas "Pantalla_Reposo" (hijo de screenAnchor)
//   clickColliders -> BoxCollider de "Pantalla_Clic" y el collider Laptop_Colision (con XRSimpleInteractable):
//                     clic en la pantalla o en el cuerpo de la laptop = enfocar
//
// Hito 6.3 (como Packet Tracer: PC -> cable de consola -> switch):
//   consolePort    -> puerto "PCn/CON" (lateral derecho, en las 10 laptops). Lo vigila LaptopConsoleLink,
//                     que llama a SetConsoleNode("sw2") al unir PCn/CON con SW2/CON, o null al soltarlo.
//   La pantalla alterna (F3 o boton) entre "pc1 - Command Prompt" y "sw2 - consola" (UseConsole).
// =============================================================================
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

public class LaptopStation : MonoBehaviour
{
    [Header("Identidad")]
    [Tooltip("Nombre visible del puesto (PC01..PC10)")]
    public string label = "PC01";
    [Tooltip("Nodo del laboratorio (contenedor clab-redes-vr-<node>)")]
    public string node = "pc1";

    [Header("Anclajes (los crea el builder)")]
    public Transform screenAnchor;
    public Transform keyboardAnchor;
    public GameObject idleScreen;
    public Collider[] clickColliders;

    [Header("Gestor")]
    public LaptopTerminalManager manager;

    [Header("Consola (hito 6.3)")]
    [Tooltip("Puerto CON de esta laptop (null = sin puerto de consola)")]
    public PortSocket consolePort;

    /// <summary>Nodo al otro lado del cable de consola (sw2), o null si no hay cable.</summary>
    public string ConsoleNode { get; private set; }
    public bool HasConsole => !string.IsNullOrEmpty(ConsoleNode);
    /// <summary>true = la pantalla muestra la consola del equipo (Terminal); false = Command Prompt de la PC.</summary>
    public bool UseConsole { get; set; }
    /// <summary>Nodo al que debe conectarse la pantalla ahora.</summary>
    public string TargetNode => UseConsole && HasConsole ? ConsoleNode : node;
    /// <summary>Texto de la barra del panel.</summary>
    public string TargetTitle => UseConsole && HasConsole ? ConsoleNode + " - consola" : node + " - Command Prompt";

    /// <summary>Lo llama LaptopConsoleLink al conectar (nodo) o desconectar (null) el cable de consola.</summary>
    public void SetConsoleNode(string consoleNode)
    {
        if (consoleNode == ConsoleNode) return;
        bool wasOnConsole = UseConsole && HasConsole;
        ConsoleNode = consoleNode;
        if (!HasConsole) UseConsole = false;
        Debug.Log("[Aula] " + label + ": cable de consola " + (HasConsole ? "conectado a " + ConsoleNode : "desconectado"));
        if (manager != null) manager.OnConsoleChanged(this, wasOnConsole && !HasConsole);
    }

    void Awake()
    {
        if (manager == null) manager = FindAnyObjectByType<LaptopTerminalManager>();
        int wired = 0;
        if (clickColliders != null)
            foreach (var c in clickColliders)
            {
                if (c == null) continue;
                var inter = c.GetComponent<XRSimpleInteractable>();
                if (inter == null) inter = c.gameObject.AddComponent<XRSimpleInteractable>();
                inter.selectEntered.AddListener(_ => { if (manager != null) manager.Focus(this); });
                wired++;
            }
        if (wired == 0) Debug.LogError("[Aula] " + name + ": LaptopStation sin 'clickColliders'.");
        ShowIdle(true);
    }

    /// <summary>Muestra u oculta el letrero de reposo de la pantalla.</summary>
    public void ShowIdle(bool on)
    {
        if (idleScreen != null && idleScreen.activeSelf != on) idleScreen.SetActive(on);
    }

    /// <summary>Hito 6.5: ultima ventana del escritorio (LaptopDesktop.View); al re-enfocar se vuelve a ella.</summary>
    [System.NonSerialized] public int LastWindow;

    /// <summary>Numero de PC (pc7 -> 7) para /pcs/{n}/ipconfig; 0 si el nodo no termina en cifras.</summary>
    public int PcNumber
    {
        get
        {
            int i = node.Length;
            while (i > 0 && char.IsDigit(node[i - 1])) i--;
            return i < node.Length && int.TryParse(node.Substring(i), out int n) ? n : 0;
        }
    }

    /// <summary>Normal de la pantalla hacia el usuario (mundo).</summary>
    public Vector3 ScreenNormal => screenAnchor != null ? -screenAnchor.forward : -transform.forward;
}
