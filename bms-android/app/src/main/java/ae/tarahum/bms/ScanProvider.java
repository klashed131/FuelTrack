package ae.tarahum.bms;
import android.content.ContentProvider;
import android.content.ContentValues;
import android.database.Cursor;
import android.database.MatrixCursor;
import android.net.Uri;
import android.os.ParcelFileDescriptor;
import android.provider.OpenableColumns;
import java.io.File;
import java.io.FileNotFoundException;
/** Temporary camera output only. Android URI grants control external camera access. */
public final class ScanProvider extends ContentProvider {
 @Override public boolean onCreate(){return true;}
 private File file(Uri u)throws FileNotFoundException{String n=u.getLastPathSegment();if(!u.getPath().startsWith("/camera/")||n==null||!n.matches("[a-f0-9-]{36}\\.jpg"))throw new FileNotFoundException();return new File(getContext().getCacheDir(),"scans/"+n);}
 @Override public ParcelFileDescriptor openFile(Uri u,String mode)throws FileNotFoundException{return ParcelFileDescriptor.open(file(u),ParcelFileDescriptor.parseMode(mode));}
 @Override public String getType(Uri u){return "image/jpeg";}
 @Override public Cursor query(Uri u,String[] columns,String selection,String[] args,String order){try{File f=file(u);String[] cs=columns==null?new String[]{OpenableColumns.DISPLAY_NAME,OpenableColumns.SIZE}:columns;MatrixCursor c=new MatrixCursor(cs);Object[] row=new Object[cs.length];for(int i=0;i<cs.length;i++)row[i]=OpenableColumns.DISPLAY_NAME.equals(cs[i])?f.getName():OpenableColumns.SIZE.equals(cs[i])?f.length():null;c.addRow(row);return c;}catch(Exception e){return null;}}
 @Override public Uri insert(Uri u,ContentValues v){throw new UnsupportedOperationException();}
 @Override public int delete(Uri u,String s,String[] a){throw new UnsupportedOperationException();}
 @Override public int update(Uri u,ContentValues v,String s,String[] a){throw new UnsupportedOperationException();}
}
