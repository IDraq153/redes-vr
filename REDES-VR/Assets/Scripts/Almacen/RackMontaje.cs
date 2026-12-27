// =============================================================================
// RackMontaje.cs  -  REDES-VR (hito 2): iman por U de un rack y guia verde / roja.
// El transform esta en el centro de la cara frontal del rack a nivel del piso, con +Z hacia fuera:
// la pose de un equipo montado es (0, altura de su U, 0) con la misma rotacion, como SW1/R1.
// INSPECTOR (lo pone el menu Almacen), en /Almacen/Racks/<A2|A3|PRACTICA>: id, U totales, U ocupadas
// (leidas de la escena) y la guia compartida /Almacen/Racks/Guia. Sin Update().
// =============================================================================
using System.Collections.Generic;
using TMPro;
using UnityEngine;

public sealed class RackMontaje : MonoBehaviour
{
    [SerializeField] string rackId;
    public int totalU = 40;
    public List<BloqueU> fijos = new List<BloqueU>();
    [Header("Guia compartida: hijos 0..3 = marco, 4 = texto")]
    public Transform guia;
    public Material verde, rojo;

    public string RackId => rackId;
    public bool EsPractica => rackId == "PRACTICA";

    static readonly List<RackMontaje> racks = new List<RackMontaje>(4);
    static readonly List<BloqueU> montados = new List<BloqueU>(8);
    static string ultimoMotivo;
    static RackMontaje guiaRack;
    static int guiaU, guiaH;
    static bool guiaValida;
    static string guiaMotivo;

    public void Configurar(string id) => rackId = id;

    void OnEnable()
    {
        if (!racks.Contains(this)) racks.Add(this);
        if (guia != null) guia.gameObject.SetActive(false);
    }

    void OnDisable() { racks.Remove(this); if (guiaRack == this) OcultarGuia(); }

    Pose PoseDe(int u, int alturaU)
        => new Pose(transform.TransformPoint(new Vector3(0f, RackLogica.CentroY(u, alturaU), 0f)), transform.rotation);

    public bool Evaluar(EquipoMontable e, int u, out Pose pose, out string motivo)
    {
        int h = e != null ? e.AlturaU : 1;
        pose = PoseDe(u, h);
        montados.Clear();
        var todos = EquipoMontable.Todos;
        for (int i = 0; i < todos.Count; i++)
        {
            var o = todos[i];
            if (o != e && o.Rack == this) montados.Add(new BloqueU(o.U, o.AlturaU, o.DeviceId));
        }
        motivo = RackLogica.Motivo(e != null && e.SoloRackPractica, EsPractica, u, h, totalU, fijos, montados);
        ultimoMotivo = motivo;
        if (motivo == null) { motivo = ""; return true; }
        return false;
    }

    public int UMasCercana(Vector3 puntoMundo, int alturaU)
    {
        Vector3 p = transform.InverseTransformPoint(puntoMundo);
        return RackLogica.UCercana(p.x, p.y, p.z, alturaU, totalU);
    }

    public void MostrarGuia(int u, int alturaU, bool valida)
    {
        if (guia == null) return;
        string motivo = valida ? null : ultimoMotivo;
        if (guiaRack == this && guiaU == u && guiaH == alturaU && guiaValida == valida && guiaMotivo == motivo && guia.gameObject.activeSelf) return;
        guiaRack = this; guiaU = u; guiaH = alturaU; guiaValida = valida; guiaMotivo = motivo;

        Pose pose = PoseDe(u, alturaU);
        guia.SetPositionAndRotation(pose.position + pose.rotation * new Vector3(0f, 0f, 0.035f), pose.rotation);
        float alto = alturaU * RackLogica.U, ancho = RackLogica.MedioAncho * 2f;
        Barra(0, new Vector3(0f, alto * 0.5f, 0f), new Vector3(ancho, 0.004f, 0.004f), valida);
        Barra(1, new Vector3(0f, -alto * 0.5f, 0f), new Vector3(ancho, 0.004f, 0.004f), valida);
        Barra(2, new Vector3(-ancho * 0.5f, 0f, 0f), new Vector3(0.004f, alto, 0.004f), valida);
        Barra(3, new Vector3(ancho * 0.5f, 0f, 0f), new Vector3(0.004f, alto, 0.004f), valida);
        var texto = guia.GetChild(4).GetComponent<TextMeshPro>();
        texto.transform.localPosition = new Vector3(0f, alto * 0.5f + 0.025f, 0.01f);
        texto.text = valida ? (EsPractica ? "Práctica" : "Rack " + rackId) + " · U" + u : motivo ?? "No vale";
        texto.color = valida ? Color.green : new Color(1f, 0.35f, 0.3f);
        guia.gameObject.SetActive(true);
    }

    void Barra(int i, Vector3 pos, Vector3 escala, bool valida)
    {
        var t = guia.GetChild(i);
        t.localPosition = pos;
        t.localScale = escala;
        t.GetComponent<MeshRenderer>().sharedMaterial = valida ? verde : rojo;
    }

    public void OcultarGuia()
    {
        if (guia != null) guia.gameObject.SetActive(false);
        guiaRack = null;
    }

    public static void OcultarTodas()
    {
        for (int i = 0; i < racks.Count; i++) racks[i].OcultarGuia();
    }

    /// <summary>Rack en cuyo hueco se mete un equipo de ese fondo con la cara frontal en 'cara' (null = ninguno).</summary>
    public static RackMontaje HuecoEn(Vector3 cara, float fondo)
    {
        for (int i = 0; i < racks.Count; i++)
        {
            Vector3 p = racks[i].transform.InverseTransformPoint(cara);
            if (Mathf.Abs(p.x) < 0.3f && RackLogica.DentroDelHueco(p.x, p.y, p.z, fondo)) return racks[i];
        }
        return null;
    }

    public static bool BuscarPorRayo(Ray rayo, float distMax, EquipoMontable e, out RackMontaje rack, out int u,
                                     out Pose pose, out bool valida, out string motivo)
    {
        rack = null; u = -1; pose = default; valida = false; motivo = "";
        if (e == null) return false;
        float mejor = distMax;
        for (int i = 0; i < racks.Count; i++)
        {
            var r = racks[i];
            Vector3 o = r.transform.InverseTransformPoint(rayo.origin), d = r.transform.InverseTransformDirection(rayo.direction);
            if (d.z > -0.05f || o.z <= 0f) continue;            // solo desde delante
            float t = -o.z / d.z;
            if (t > mejor) continue;
            Vector3 p = o + d * t;
            if (Mathf.Abs(p.x) > RackLogica.MedioAncho + 0.04f) continue;
            int ur = RackLogica.UCercana(p.x, p.y, 0f, e.AlturaU, r.totalU);
            if (ur < 0) continue;
            mejor = t; rack = r; u = ur;
        }
        if (rack == null) return false;
        valida = rack.Evaluar(e, u, out pose, out motivo);
        return true;
    }

    public static bool BuscarPorPose(Pose cara, float distMax, EquipoMontable e, out RackMontaje rack, out int u,
                                     out Pose pose, out bool valida, out string motivo)
    {
        rack = null; u = -1; pose = default; valida = false; motivo = "";
        if (e == null) return false;
        float mejor = distMax * distMax;
        for (int i = 0; i < racks.Count; i++)
        {
            var r = racks[i];
            if (Quaternion.Angle(cara.rotation, r.transform.rotation) > 60f) continue;   // de espaldas o de lado no
            int ur = r.UMasCercana(cara.position, e.AlturaU);
            if (ur < 0) continue;
            float d = (r.PoseDe(ur, e.AlturaU).position - cara.position).sqrMagnitude;
            if (d > mejor) continue;
            mejor = d; rack = r; u = ur;
        }
        if (rack == null) return false;
        valida = rack.Evaluar(e, u, out pose, out motivo);
        return true;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reiniciar() { racks.Clear(); guiaRack = null; ultimoMotivo = guiaMotivo = null; }
}
