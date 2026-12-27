// =============================================================================
// AlmacenEstado.cs  -  REDES-VR: lo que "Almacen > 1. Montar" cambio en la escena,
// para que "2. Quitar" lo deje como estaba. Solo datos; no tiene codigo en ejecucion.
// Vive en /Almacen/_Estado (lo pone AlmacenBuilder; no se configura nada a mano).
// =============================================================================
using System.Collections.Generic;
using UnityEngine;

public class AlmacenEstado : MonoBehaviour
{
    public bool habiaCombinado;                                   // habia /Combinado_Fijos antes de montar
    public List<GameObject> fijosApagados = new List<GameObject>();   // Fijos_* separados (contenian piezas cambiadas)
    public List<Renderer> originalesSueltos = new List<Renderer>();   // sacados de CombinadoEstado.renderersApagados
    public List<GameObject> activados = new List<GameObject>();    // estaban apagados y se encendieron
    public List<GameObject> desactivados = new List<GameObject>(); // estaban encendidos y se apagaron
    public List<Renderer> renderersApagados = new List<Renderer>();
    public List<Collider> collidersApagados = new List<Collider>();
    public List<GameObject> objetosConFlags = new List<GameObject>();
    public List<int> flagsOriginales = new List<int>();
    public BoxCollider rackPractica;                              // colisionador de Rack_A4
    public Vector3 rackCentro, rackMedida;
    public MeshFilter combinadoM3;                                // malla M3 del DC sustituida
    public Mesh mallaM3Original;
    public List<CableLineRenderer> consolas = new List<CableLineRenderer>();   // hito 3: cables de T1/T2 alargados
    public List<float> consolasLargo = new List<float>();
    public List<bool> consolasPiso = new List<bool>();
}
