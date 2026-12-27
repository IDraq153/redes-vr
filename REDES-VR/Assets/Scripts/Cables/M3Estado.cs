// =============================================================================
// M3Estado.cs  -  REDES-VR (M3): lo que "M3 Orden racks > Aplicar" cambio, para poder revertirlo.
// Solo datos; no tiene codigo en ejecucion.
// =============================================================================
using System.Collections.Generic;
using UnityEngine;

public class M3Estado : MonoBehaviour
{
    public List<GameObject> desactivados = new List<GameObject>();
    public List<Renderer> renderersApagados = new List<Renderer>();
    public List<GameObject> creadosFuera = new List<GameObject>();
    public List<MeshFilter> filtros = new List<MeshFilter>();
    public List<Mesh> mallasOriginales = new List<Mesh>();
    public Transform puerta;
    public Vector3 puertaPosicion;
}
