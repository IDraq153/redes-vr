// SillasEstado.cs - REDES-VR: como estaban las sillas antes de "Sillas movibles > Aplicar". Solo datos.
using System;
using System.Collections.Generic;
using UnityEngine;

public class SillasEstado : MonoBehaviour
{
    [Serializable]
    public class Registro
    {
        public GameObject silla;
        public Vector3 pos;
        public Quaternion rot;
        public List<int> flags = new List<int>();   // flags estaticos de la silla y sus hijos
        public bool renderEncendido;
        public int receiveGI, lightProbes;
        public bool colisionMalla;
    }

    public List<Registro> sillas = new List<Registro>();
    public List<GameObject> fijosApagados = new List<GameObject>();   // piezas de /Combinado_Fijos desactivadas
}
