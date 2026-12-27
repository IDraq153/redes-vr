// ConectoresCatalogo.cs - REDES-VR (M1). Referencias a mallas/materiales de los conectores.
// Lo crea y rellena REDES-VR > Modelos > M1 Conectores > 1. Se guarda en Assets/Resources/ConectoresM1.asset
// para que ConectorVisual pueda reinstalarse solo (por ejemplo tras un "Montar aula").
using UnityEngine;

public class ConectoresCatalogo : ScriptableObject
{
    public const string Recurso = "ConectoresM1";

    [Tooltip("false = no instalar nada en ejecucion (lo pone 'Revertir').")]
    public bool activo = true;

    [Header("RJ45 de red (Conector_RJ45.fbx)")]
    public Mesh rj45Plug;
    public Mesh rj45Bota;
    [Header("RJ45 de consola")]
    public Mesh consolaPlug;
    public Mesh consolaBota;
    [Header("USB-A de consola")]
    public Mesh usbBota;
    [Header("Receptaculos USB en laptop y terminal")]
    public Mesh puertoLaptop;
    public Mesh puertoTerminal;
    [Header("Materiales")]
    public Material cristal;
    public Material botaAzul, botaNaranja, botaCeleste, botaMorada;
    [Header("Cables troncales (bota morada)")]
    public string[] troncales = (string[])TroncalesDefecto.Clone();

    /// <summary>Unica lista de cables troncales (la usan ConectorVisual y CableTubular).</summary>
    public static readonly string[] TroncalesDefecto =
    {
        "Aula_RK05", "Aula_RK06", "Aula_RK07", "Aula_RK08", "Aula_RK09",
        "DC_PPD21", "DC_R2_01", "DC_R2_02", "DC_R2_03"
    };

    public static ConectoresCatalogo Cargar() => Resources.Load<ConectoresCatalogo>(Recurso);
}
