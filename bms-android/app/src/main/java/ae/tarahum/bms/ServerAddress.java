package ae.tarahum.bms;
import java.net.URI;
import java.util.Locale;
/** Server origin only; credentials, queries and arbitrary URL schemes are rejected. */
public final class ServerAddress {
 public static String normalize(String value) {
  String input=value.trim();if(!input.contains("://"))input="http://"+input;
  URI u;try{u=URI.create(input);}catch(Exception e){throw new IllegalArgumentException("Enter the BMS server address.");}
  String scheme=u.getScheme()==null?"":u.getScheme().toLowerCase(Locale.ROOT),host=u.getHost();
  if((!scheme.equals("http")&&!scheme.equals("https"))||host==null||u.getUserInfo()!=null||u.getQuery()!=null||u.getFragment()!=null)throw new IllegalArgumentException("Use the server's HTTP or HTTPS address without a username, query or fragment.");
  String path=u.getPath();if(path!=null&&!path.isEmpty()&&!path.equals("/")&&!path.equals("/mobile"))throw new IllegalArgumentException("Enter the server address, for example http://192.168.1.20:8765");
  if(scheme.equals("http")&&!isLocalHost(host))throw new IllegalArgumentException("HTTP is limited to a local server IP or local hostname. Use HTTPS for a public server.");
  int port=u.getPort();if(port==0||port>65535||port< -1)throw new IllegalArgumentException("Invalid port.");
  return scheme+"://"+host.toLowerCase(Locale.ROOT)+(port==-1?"":":"+port);
 }
 static boolean isLocalHost(String h){
  h=h.toLowerCase(Locale.ROOT);if(h.equals("localhost")||h.equals("[::1]")||h.equals("::1")||h.endsWith(".local")||h.matches("[a-z][a-z0-9-]*"))return true;
  String[] p=h.split("\\.");if(p.length!=4)return false;int[] n=new int[4];try{for(int i=0;i<4;i++){if(!p[i].matches("[0-9]{1,3}"))return false;n[i]=Integer.parseInt(p[i]);if(n[i]>255)return false;}}catch(Exception e){return false;}
  return n[0]==10||n[0]==127||(n[0]==192&&n[1]==168)||(n[0]==172&&n[1]>=16&&n[1]<=31)||(n[0]==100&&n[1]>=64&&n[1]<=127);
 }
 public static boolean sameOrigin(String base,String value){try{if(value.startsWith("blob:"))value=value.substring(5);URI b=URI.create(base),u=URI.create(value);return u.getUserInfo()==null&&b.getScheme().equalsIgnoreCase(u.getScheme())&&b.getHost().equalsIgnoreCase(u.getHost())&&port(b)==port(u);}catch(Exception e){return false;}}
 private static int port(URI u){return u.getPort()!=-1?u.getPort():"https".equalsIgnoreCase(u.getScheme())?443:80;}
}
